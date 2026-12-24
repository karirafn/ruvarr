namespace Ruvarr.Infrastructure.FFmpeg;

internal sealed class FfmpegService(IConfiguration configuration, TimeProvider timeProvider, ILogger<FfmpegService> logger) : IFfmpegService
{
    private const double SilenceDetectionDuration = 15.0;
    private const double WindowPreSlack = 0.5;
    private const double WindowPostSlack = 1.0;
    private const double MinimumTrimPoint = 0.15;

    // A server that stops sending without closing the connection leaves FFmpeg waiting forever.
    private static readonly TimeSpan StallLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StallCheckInterval = TimeSpan.FromSeconds(30);

    // Copying streams takes seconds; a subtitle server that stops answering must not hold up the queue.
    private static readonly TimeSpan EmbedSubtitlesLimit = TimeSpan.FromMinutes(10);

    private readonly string _ffmpegPath = configuration.GetValue("Ruvarr:FfmpegPath", "ffmpeg");

    public async Task DownloadAsync(Uri uri, string filepath, string title, IProgress<FfmpegProgressData>? progress = null, CancellationToken cancellationToken = default)
    {
        List<string> argumentList = new FfmpegArgumentsBuilder()
            .WithInput(uri)
            .WithLogLevel("verbose")
            .WithCodec("copy")
            .WithAudioBitStreamFilter("aac_adtstoasc")
            .WithOutput(filepath)
            .OverwriteOutputFiles()
            .ShowStats()
            .HideCopyrightBanner()
            .WithMetadata("title", title)
            .Build();

        long? estimatedTotalBytes = null;
        int segmentLossLineCount = 0;

        void ReportProgress(string line)
        {
            if (FfmpegSegmentLossParser.IsSegmentLoss(line))
            {
                segmentLossLineCount++;
            }

            if (progress is null)
            {
                return;
            }

            estimatedTotalBytes ??= FfmpegStderrParser.TryParseDuration(line);

            FfmpegProgressData? data = FfmpegStderrParser.TryParse(line);
            if (data is not null)
            {
                progress.Report(data with { EstimatedTotalBytes = estimatedTotalBytes });
            }
        }

        using CancellationTokenSource stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        long lastLength = -1;
        DateTimeOffset lastGrowthAt = timeProvider.GetUtcNow();

        void CheckForStall()
        {
            long? length = TryGetFileLength(filepath);
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (length > lastLength)
            {
                lastLength = length.Value;
                lastGrowthAt = now;
                return;
            }

            if (now - lastGrowthAt >= StallLimit)
            {
                stallCts.Cancel();
            }
        }

        try
        {
            // DisposeAsync waits for a running callback, so none can touch stallCts after it is disposed.
            await using (timeProvider.CreateTimer(_ => CheckForStall(), null, StallCheckInterval, StallCheckInterval))
            {
                await FfmpegProcessRunner.RunAsync(_ffmpegPath, argumentList, ReportProgress, onStdoutLine: null, stallCts.Token);
            }
        }
        catch (OperationCanceledException) when (stallCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"FFmpeg output has not grown for {StallLimit.TotalMinutes} minutes; download stopped.");
        }

        // FFmpeg skips unreachable segments and still exits 0, which would leave a file with content missing.
        if (segmentLossLineCount > 0)
        {
            throw new FfmpegSegmentLossException(segmentLossLineCount);
        }
    }

    public async Task EmbedSubtitlesAsync(string filepath, Uri subtitles, CancellationToken cancellationToken = default)
    {
        string tempFilePath = Path.ChangeExtension(filepath, ".tmp" + Path.GetExtension(filepath));

        // FFmpeg applies an option to the next -i that follows it, so both inputs come before every output option.
        List<string> embedArgs = new FfmpegArgumentsBuilder()
            .WithInput(filepath)
            .WithInput(subtitles)
            .WithMap("0")
            .WithMap("1:s:0")
            .WithCodec("copy")
            .WithSubtitleCodec("mov_text")
            .WithStreamMetadata("s:s:0", "language", "isl")
            .OverwriteOutputFiles()
            .HideCopyrightBanner()
            .WithOutput(tempFilePath)
            .Build();

        using CancellationTokenSource limitCts = new(EmbedSubtitlesLimit, timeProvider);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limitCts.Token);

        try
        {
            await FfmpegProcessRunner.RunAsync(_ffmpegPath, embedArgs, onStderrLine: null, onStdoutLine: null, linkedCts.Token);
            File.Move(tempFilePath, filepath, overwrite: true);
        }
        catch (OperationCanceledException) when (limitCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            DeleteIfExists(tempFilePath);
            throw new TimeoutException($"Embedding subtitles took longer than {EmbedSubtitlesLimit.TotalMinutes} minutes; stopped.");
        }
        catch
        {
            DeleteIfExists(tempFilePath);
            throw;
        }
    }

    public async Task<TimeSpan?> DetectTrimPointAsync(string filepath, CancellationToken cancellationToken = default)
    {
        List<string> silenceArgs = new FfmpegArgumentsBuilder()
            .WithInput(filepath)
            .WithAudioFilter("silencedetect=n=-40dB:d=0.2")
            .WithDuration(SilenceDetectionDuration)
            .HideCopyrightBanner()
            .WithNullOutput()
            .Build();

        List<string> stderrLines = [];
        await FfmpegProcessRunner.RunAsync(_ffmpegPath, silenceArgs, stderrLines.Add, onStdoutLine: null, cancellationToken);

        double? silenceStart = null;
        double? silenceEnd = null;

        foreach (string line in stderrLines)
        {
            silenceStart ??= FfmpegSilenceParser.TryParseSilenceStart(line);
            silenceEnd ??= FfmpegSilenceParser.TryParseSilenceEnd(line);

            if (silenceStart is not null && silenceEnd is not null)
            {
                break;
            }
        }

        if (silenceStart is null || silenceEnd is null)
        {
            logger.LogDebug("No silence detected in first {Duration}s of {FilePath}", SilenceDetectionDuration, filepath);
            return null;
        }

        double sceneDuration = silenceEnd.Value + WindowPostSlack;

        List<string> sceneArgs = new FfmpegArgumentsBuilder()
            .WithInput(filepath)
            .WithVideoFilter(@"select=gt(scene\,0.2),metadata=print:file=-")
            .WithDuration(sceneDuration)
            .WithNoAudio()
            .HideCopyrightBanner()
            .WithNullOutput()
            .Build();

        List<string> stdoutLines = [];
        await FfmpegProcessRunner.RunAsync(_ffmpegPath, sceneArgs, onStderrLine: null, stdoutLines.Add, cancellationToken);

        List<(double PtsTime, double SceneScore)> sceneChanges = [];
        double? pendingPtsTime = null;

        foreach (string line in stdoutLines)
        {
            double? ptsTime = FfmpegSceneParser.TryParsePtsTime(line);
            if (ptsTime is not null)
            {
                pendingPtsTime = ptsTime;
                continue;
            }

            double? sceneScore = FfmpegSceneParser.TryParseSceneScore(line);
            if (sceneScore is not null && pendingPtsTime is not null)
            {
                sceneChanges.Add((pendingPtsTime.Value, sceneScore.Value));
                pendingPtsTime = null;
            }
        }

        return FindTrimPoint(silenceStart.Value, silenceEnd.Value, sceneChanges);
    }

    public async Task TrimStartAsync(string filepath, TimeSpan trimPoint, CancellationToken cancellationToken = default)
    {
        string tempFilePath = Path.ChangeExtension(filepath, ".tmp" + Path.GetExtension(filepath));

        List<string> trimArgs = new FfmpegArgumentsBuilder()
            .WithInput(filepath)
            // Without it FFmpeg keeps one video and one audio stream and drops the subtitle track.
            .WithMap("0")
            .WithCodec("copy")
            .WithSeekOutput(trimPoint.TotalSeconds)
            .OverwriteOutputFiles()
            .HideCopyrightBanner()
            .WithOutput(tempFilePath)
            .Build();

        try
        {
            await FfmpegProcessRunner.RunAsync(_ffmpegPath, trimArgs, onStderrLine: null, onStdoutLine: null, cancellationToken);
            File.Move(tempFilePath, filepath, overwrite: true);
        }
        catch
        {
            DeleteIfExists(tempFilePath);
            throw;
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static long? TryGetFileLength(string filepath)
    {
        try
        {
            return new FileInfo(filepath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static TimeSpan? FindTrimPoint(
        double silenceStart,
        double silenceEnd,
        IReadOnlyList<(double PtsTime, double SceneScore)> sceneChanges)
    {
        double windowStart = Math.Max(0, silenceStart - WindowPreSlack);
        double windowEnd = silenceEnd + WindowPostSlack;

        foreach ((double ptsTime, double _) in sceneChanges)
        {
            if (ptsTime >= windowStart && ptsTime <= windowEnd && ptsTime >= MinimumTrimPoint)
            {
                return TimeSpan.FromSeconds(ptsTime);
            }
        }

        return null;
    }
}
