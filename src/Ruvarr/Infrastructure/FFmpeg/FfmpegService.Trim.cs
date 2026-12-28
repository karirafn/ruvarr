using System.ComponentModel;
using System.Globalization;

namespace Ruvarr.Infrastructure.FFmpeg;

internal sealed partial class FfmpegService
{
    // Each command reads a few seconds or copies streams, so ten minutes means it hangs (as EmbedSubtitlesLimit).
    private static readonly TimeSpan TrimCommandLimit = TimeSpan.FromMinutes(10);

    // Frames are stored out of display order, so a copied stream stops a few frames late; without the margin
    // frames of the next program slipped through.
    private const double EndMargin = 0.2;

    private const double HeadEndMargin = 0.001;
    private const double KeyframeSearchSeconds = 60;
    private const double KeyframeTolerance = 0.001;
    private const double DecodeCheckSeconds = 10;
    private const double StartTolerance = 0.05;
    private const double LengthTolerance = 0.3;
    private const int Decimals = 3;

    private const string SilenceFilter = "silencedetect=n=-40dB:d=0.2";
    private const string SceneFilter = @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-";
    private const string MotionFilter = "scale=320:-2,format=gray,signalstats,metadata=print:key=lavfi.signalstats.YDIF:file=-";

    // start_time=0 pads the first frame back to the window's start, so file number n is the picture at n/10 s.
    // FFmpeg's JPEG encoder rejects limited-range video, hence out_range=full and yuvj420p.
    private const string FrameFilter = @"fps=10:start_time=0,scale=w=min(208\,iw):h=-2:out_range=full,format=yuvj420p";
    private const string FrameQuality = "5";
    private const string FramePattern = "%03d.jpg";

    public Task<EdgeMeasurements> MeasureEdgesAsync(string filepath, CancellationToken cancellationToken = default) =>
        MeasureEdgesOfAsync(filepath, null, null, cancellationToken);

    // FFmpeg reads only the segments of an HLS playlist that cover the requested window.
    public Task<EdgeMeasurements> MeasureEdgesAsync(Uri stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return MeasureEdgesOfAsync(stream.ToString(), null, null, cancellationToken);
    }

    // The pictures are a second output of the measuring commands, so the stream is read no more than without them.
    public async Task<EdgeFrames> MeasureEdgesWithFramesAsync(Uri stream, string framesDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(framesDirectory);

        string startFolder = Directory.CreateDirectory(Path.Combine(framesDirectory, "start")).FullName;
        string endFolder = Directory.CreateDirectory(Path.Combine(framesDirectory, "end")).FullName;
        EdgeMeasurements measurements = await MeasureEdgesOfAsync(stream.ToString(), startFolder, endFolder, cancellationToken);

        return new EdgeFrames(measurements, FramesIn(startFolder), FramesIn(endFolder));
    }

    private static WindowFrames FramesIn(string folder) =>
        new([.. Directory.EnumerateFiles(folder, "*.jpg").Order(StringComparer.Ordinal)]);

    private async Task<EdgeMeasurements> MeasureEdgesOfAsync(
        string filepath, string? startFrames, string? endFrames, CancellationToken cancellationToken)
    {
        MediaProbe probe = await ProbeAsync(filepath, cancellationToken);
        bool hasVideo = probe.VideoCodec is not null;

        (List<double> startCuts, List<Silence> startSilences) = await MeasureWindowAsync(
            filepath, fromEnd: false, probe.HasAudio, hasVideo ? startFrames : null, cancellationToken);
        (List<double> endCuts, List<Silence> endSilences) = await MeasureWindowAsync(
            filepath, fromEnd: true, probe.HasAudio, hasVideo ? endFrames : null, cancellationToken);

        double? motion = null;
        if (TrimRule.FindStartCandidate(startSilences, startCuts) is { } candidate)
        {
            List<FrameMotion> frames = await MeasureStartMotionAsync(filepath, cancellationToken);
            motion = MotionMedian.Before(frames, candidate);
        }

        return new EdgeMeasurements(startCuts, startSilences, motion, endCuts, endSilences);
    }

    public async Task<TrimOutcome> TrimAsync(string filepath, double startCut, double endCut, CancellationToken cancellationToken = default)
    {
        TrimFiles files = new(filepath);
        try
        {
            return await TrimIntoAsync(files, startCut, endCut, cancellationToken);
        }
        catch (Exception ex) when (ex is FfmpegProcessException or TimeoutException or Win32Exception or IOException
            && !cancellationToken.IsCancellationRequested)
        {
            return new TrimOutcome.Untrimmed($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            files.DeleteTemporary();
        }
    }

    private async Task<TrimOutcome> TrimIntoAsync(TrimFiles files, double startCut, double endCut, CancellationToken cancellationToken)
    {
        MediaProbe source = await ProbeAsync(files.Source, cancellationToken);

        if (source.VideoCodec != "h264")
        {
            return new TrimOutcome.Untrimmed($"the video is {source.VideoCodec ?? "missing"}, not H.264");
        }

        if (source.Duration is not { } duration)
        {
            return new TrimOutcome.Untrimmed("the file has no length");
        }

        double start = Math.Round(startCut, Decimals);
        double end = Math.Round(endCut > 0 ? duration - endCut - EndMargin : duration, Decimals);
        double length = Math.Round(end - start, Decimals);

        double keyframe = start;
        if (start > 0)
        {
            if (await FindKeyframeAsync(files.Source, start, cancellationToken) is not { } found || found >= end)
            {
                return new TrimOutcome.Untrimmed("no keyframe between the start cut and the end");
            }

            keyframe = Math.Round(found, Decimals);
        }

        bool hasHead = keyframe - start > KeyframeTolerance;
        if (hasHead)
        {
            await RunLimitedAsync(_ffmpegPath, HeadArguments(files, start, keyframe), null, null, cancellationToken);
        }

        await RunLimitedAsync(_ffmpegPath, RestArguments(files, keyframe, end), null, null, cancellationToken);

        if (source.HasAudio)
        {
            await RunLimitedAsync(_ffmpegPath, SideStreamArguments(files.Source, "0:a", start, length, files.Audio), null, null, cancellationToken);
        }

        if (source.HasSubtitles)
        {
            await RunLimitedAsync(_ffmpegPath, SideStreamArguments(files.Source, "0:s", start, length, files.Subtitles), null, null, cancellationToken);
        }

        await RunLimitedAsync(_ffmpegPath, JoinArguments(files, hasHead, source), null, null, cancellationToken);

        if (await CheckResultAsync(files.Output, source.HasAudio, length, keyframe - start, cancellationToken) is { } failure)
        {
            return new TrimOutcome.Untrimmed(failure);
        }

        File.Move(files.Output, files.Source, overwrite: true);
        return new TrimOutcome.Trimmed(start, Math.Max(0, Math.Round(duration - end, Decimals)));
    }

    private static List<string> HeadArguments(TrimFiles files, double start, double keyframe) => new FfmpegArgumentsBuilder()
        .HideCopyrightBanner()
        .WithSeekInput(start)
        .WithInput(files.Source)
        .WithOption("-t", Seconds(keyframe - start - HeadEndMargin))
        .WithMap("0:v")
        .WithOption("-c:v", "libx264")
        .WithOption("-preset", "medium")
        .WithOption("-crf", "16")
        .WithOption("-pix_fmt", "yuv420p")
        .WithOption("-bsf:v", "h264_mp4toannexb")
        .OverwriteOutputFiles()
        .WithOutput(files.Head)
        .Build();

    private static List<string> RestArguments(TrimFiles files, double keyframe, double end) => new FfmpegArgumentsBuilder()
        .HideCopyrightBanner()
        .WithSeekInput(keyframe)
        .WithInput(files.Source)
        .WithOption("-t", Seconds(end - keyframe))
        .WithMap("0:v")
        .WithCodec("copy")
        .WithOption("-bsf:v", "h264_mp4toannexb")
        .OverwriteOutputFiles()
        .WithOutput(files.Rest)
        .Build();

    // A seek after -i cuts copied sound and subtitles at the cut itself; before -i, the sound kept a hidden
    // second and the subtitles shifted by up to 1.5 s.
    private static List<string> SideStreamArguments(string source, string map, double start, double length, string output) => new FfmpegArgumentsBuilder()
        .HideCopyrightBanner()
        .WithInput(source)
        .WithMap(map)
        .WithCodec("copy")
        .WithOption("-ss", Seconds(start))
        .WithOption("-t", Seconds(length))
        .OverwriteOutputFiles()
        .WithOutput(output)
        .Build();

    private static List<string> JoinArguments(TrimFiles files, bool hasHead, MediaProbe source)
    {
        FfmpegArgumentsBuilder builder = new FfmpegArgumentsBuilder()
            .HideCopyrightBanner()
            .WithInput(hasHead ? $"concat:{files.Head}|{files.Rest}" : files.Rest);

        int inputs = 1;
        if (source.HasAudio)
        {
            builder.WithInput(files.Audio);
            inputs++;
        }

        if (source.HasSubtitles)
        {
            builder.WithInput(files.Subtitles);
            inputs++;
        }

        // The source is opened only for its title and other file metadata.
        builder.WithInput(files.Source).WithMap("0:v");

        int next = 1;
        if (source.HasAudio)
        {
            builder.WithMap($"{next++}:a");
        }

        if (source.HasSubtitles)
        {
            builder.WithMap($"{next}:s");
        }

        return builder
            .WithCodec("copy")
            .WithOption("-map_metadata", inputs.ToString(CultureInfo.InvariantCulture))
            .OverwriteOutputFiles()
            .WithOutput(files.Output)
            .Build();
    }

    private async Task<string?> CheckResultAsync(string output, bool hasAudio, double expectedLength, double joinAt, CancellationToken cancellationToken)
    {
        MediaProbe result = await ProbeAsync(output, cancellationToken);

        if (result.VideoStart is not { } videoStart || Exceeds(videoStart, StartTolerance))
        {
            return $"the video starts at {result.VideoStart?.ToString(CultureInfo.InvariantCulture) ?? "an unknown time"}";
        }

        if (hasAudio && (result.AudioStart is not { } audioStart || Exceeds(audioStart, StartTolerance)))
        {
            return $"the sound starts at {result.AudioStart?.ToString(CultureInfo.InvariantCulture) ?? "an unknown time"}";
        }

        if (result.Duration is not { } length || Exceeds(length - expectedLength, LengthTolerance))
        {
            return $"the result is {result.Duration?.ToString(CultureInfo.InvariantCulture) ?? "of unknown"} s long, not {Seconds(expectedLength)} s";
        }

        List<string> errors = [];
        List<string> decodeArguments = new FfmpegArgumentsBuilder()
            .WithOption("-v", "error")
            .WithInput(output)
            .WithOption("-t", Seconds(joinAt + DecodeCheckSeconds))
            .WithNullOutput()
            .Build();
        await RunLimitedAsync(_ffmpegPath, decodeArguments, line => AddIfNotBlank(errors, line), null, cancellationToken);

        return errors.Count > 0 ? $"decoding past the join reported: {errors[0]}" : null;
    }

    private async Task<double?> FindKeyframeAsync(string source, double start, CancellationToken cancellationToken)
    {
        List<string> lines = [];
        List<string> arguments =
        [
            "-v", "error",
            "-select_streams", "v:0",
            "-read_intervals", $"{Seconds(start)}%+{Seconds(KeyframeSearchSeconds)}",
            "-show_entries", "packet=pts_time,flags",
            "-of", "csv=p=0",
            source,
        ];
        await RunLimitedAsync(_ffprobePath, arguments, null, lines.Add, cancellationToken);
        return FfprobeOutputParser.FindKeyframeAtOrAfter(lines, start, KeyframeTolerance);
    }

    private async Task<MediaProbe> ProbeAsync(string filepath, CancellationToken cancellationToken)
    {
        List<string> lines = [];
        List<string> arguments =
        [
            "-v", "error",
            "-show_entries", "stream=codec_type,codec_name,start_time:format=duration",
            "-of", "json",
            filepath,
        ];
        await RunLimitedAsync(_ffprobePath, arguments, null, lines.Add, cancellationToken);
        return FfprobeOutputParser.ParseStreams(string.Join('\n', lines));
    }

    private async Task<(List<double> SceneCuts, List<Silence> Silences)> MeasureWindowAsync(
        string filepath, bool fromEnd, bool hasAudio, string? framesFolder, CancellationToken cancellationToken)
    {
        FfmpegArgumentsBuilder builder = new FfmpegArgumentsBuilder().HideCopyrightBanner();
        builder = fromEnd
            ? builder.WithSeekFromEnd(TrimRule.WindowSeconds)
            : builder.WithDuration(TrimRule.WindowSeconds);
        builder.WithInput(filepath);
        if (hasAudio)
        {
            builder.WithAudioFilter(SilenceFilter);
        }

        List<string> arguments = builder.WithVideoFilter(SceneFilter).WithNullOutput().Build();
        if (framesFolder is not null)
        {
            arguments.AddRange([
                "-map", "0:v:0",
                "-vf", FrameFilter,
                "-q:v", FrameQuality,
                "-start_number", "0",
                Path.Combine(framesFolder, FramePattern),
            ]);
        }

        List<string> stderr = [];
        List<double> sceneCuts = [];
        await RunLimitedAsync(
            _ffmpegPath,
            arguments,
            stderr.Add,
            line =>
            {
                if (FfmpegSceneParser.TryParsePtsTime(line) is { } time)
                {
                    sceneCuts.Add(time);
                }
            },
            cancellationToken);

        return (sceneCuts, ParseSilences(stderr));
    }

    private async Task<List<FrameMotion>> MeasureStartMotionAsync(string filepath, CancellationToken cancellationToken)
    {
        List<string> arguments = new FfmpegArgumentsBuilder()
            .HideCopyrightBanner()
            .WithDuration(TrimRule.WindowSeconds)
            .WithInput(filepath)
            .WithNoAudio()
            .WithVideoFilter(MotionFilter)
            .WithNullOutput()
            .Build();

        List<FrameMotion> frames = [];
        double? pending = null;
        await RunLimitedAsync(
            _ffmpegPath,
            arguments,
            null,
            line =>
            {
                if (FfmpegSceneParser.TryParsePtsTime(line) is { } time)
                {
                    pending = time;
                }
                else if (pending is { } frameTime && FfmpegSignalStatsParser.TryParseYdif(line) is { } ydif)
                {
                    frames.Add(new FrameMotion(frameTime, ydif));
                    pending = null;
                }
            },
            cancellationToken);

        return frames;
    }

    // A silence still running when the window ends is closed at the window's end.
    private static List<Silence> ParseSilences(List<string> stderr)
    {
        List<Silence> silences = [];
        double? open = null;

        foreach (string line in stderr)
        {
            if (FfmpegSilenceParser.TryParseSilenceStart(line) is { } start)
            {
                open = start;
            }
            else if (FfmpegSilenceParser.TryParseSilenceEnd(line) is { } end && open is { } begun)
            {
                silences.Add(new Silence(begun, end));
                open = null;
            }
        }

        if (open is { } unfinished)
        {
            silences.Add(new Silence(unfinished, TrimRule.WindowSeconds));
        }

        return silences;
    }

    private async Task RunLimitedAsync(
        string executable,
        List<string> arguments,
        Action<string>? onStderrLine,
        Action<string>? onStdoutLine,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource limitCts = new(TrimCommandLimit, timeProvider);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limitCts.Token);

        try
        {
            await FfmpegProcessRunner.RunAsync(executable, arguments, onStderrLine, onStdoutLine, linkedCts.Token);
        }
        catch (OperationCanceledException) when (limitCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{Path.GetFileName(executable)} took longer than {TrimCommandLimit.TotalMinutes} minutes; stopped.");
        }
    }

    private static void AddIfNotBlank(List<string> lines, string line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            lines.Add(line);
        }
    }

    // Rounded first, so a difference of exactly the tolerance passes despite binary floating point.
    private static bool Exceeds(double difference, double tolerance) =>
        Math.Round(Math.Abs(difference), Decimals) > tolerance;

    private static string Seconds(double value) =>
        Math.Round(value, Decimals).ToString(CultureInfo.InvariantCulture);

    private static string FindFfprobe(string ffmpegPath)
    {
        string? directory = Path.GetDirectoryName(ffmpegPath);
        if (string.IsNullOrEmpty(directory))
        {
            return "ffprobe";
        }

        string besideFfmpeg = Path.Combine(directory, "ffprobe" + Path.GetExtension(ffmpegPath));
        return File.Exists(besideFfmpeg) ? besideFfmpeg : "ffprobe";
    }

    /// <summary>Temporary files beside the download, in the incomplete directory.</summary>
    private sealed class TrimFiles(string source)
    {
        private readonly string _stem = Path.Combine(
            Path.GetDirectoryName(source) ?? string.Empty,
            Path.GetFileNameWithoutExtension(source));

        public string Source { get; } = source;

        public string Head => _stem + ".trim-head.ts";

        public string Rest => _stem + ".trim-rest.ts";

        public string Audio => _stem + ".trim-audio.mp4";

        public string Subtitles => _stem + ".trim-subtitles.mp4";

        public string Output => _stem + ".trim-out" + Path.GetExtension(Source);

        public void DeleteTemporary()
        {
            foreach (string path in (string[])[Head, Rest, Audio, Subtitles, Output])
            {
                DeleteIfExists(path);
            }
        }
    }
}
