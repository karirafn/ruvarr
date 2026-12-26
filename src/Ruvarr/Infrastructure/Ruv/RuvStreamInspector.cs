using System.Globalization;
using System.Text.RegularExpressions;

namespace Ruvarr.Infrastructure.Ruv;

internal sealed partial class RuvStreamInspector(HttpClient httpClient, ILogger<RuvStreamInspector> logger) : IRuvStreamInspector
{
    private const string MasterPlaylistMarker = "#EXT-X-STREAM-INF";
    private const string ExtInfMarker = "#EXTINF:";

    public async Task<StreamFormat> ReadStreamFormatAsync(Uri m3u8Uri, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(m3u8Uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return StreamFormat.Unknown;
            }

            string content = await response.Content.ReadAsStringAsync(cancellationToken);
            return ReadHighestResolutionFormat(content.Split('\n'));
        }
#pragma warning disable CA1031 // An unreadable playlist only leaves the quality tags out of the file name
        // HttpClient.Timeout surfaces as TaskCanceledException without the caller's token being cancelled, so filter on the token, not the exception type.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Could not read stream format from playlist {PlaylistUri}", m3u8Uri);
            return StreamFormat.Unknown;
        }
    }

    // FFmpeg without -map picks the video stream with the most pixels (map_auto_video in fftools/ffmpeg_mux_init.c),
    // so the highest-resolution variant describes the downloaded file, whatever its BANDWIDTH.
    private static StreamFormat ReadHighestResolutionFormat(string[] lines)
    {
        List<((int Width, int Height)? Resolution, StreamFormat Format)> variants = [];

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith(MasterPlaylistMarker, StringComparison.Ordinal))
            {
                continue;
            }

            (int Width, int Height)? resolution = ParseResolution(trimmed);
            Match codecs = CodecsPattern().Match(trimmed);
            variants.Add((resolution, StreamFormat.FromVariant(resolution, codecs.Success ? codecs.Groups[1].Value : null)));
        }

        List<((int Width, int Height)? Resolution, StreamFormat Format)> sized = [.. variants.Where(v => v.Resolution is not null)];
        if (sized.Count == 0)
        {
            return variants.Select(v => v.Format).FirstOrDefault(f => f.CodecTag is not null) ?? StreamFormat.Unknown;
        }

        long mostPixels = sized.Max(v => Pixels(v.Resolution!.Value));
        List<StreamFormat> largest = [.. sized.Where(v => Pixels(v.Resolution!.Value) == mostPixels).Select(v => v.Format)];
        return largest.FirstOrDefault(f => f.CodecTag is not null) ?? largest[0];
    }

    private static long Pixels((int Width, int Height) resolution) => (long)resolution.Width * resolution.Height;

    private static (int Width, int Height)? ParseResolution(string streamInfLine)
    {
        Match match = ResolutionPattern().Match(streamInfLine);
        return match.Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            && width > 0
            && height > 0
                ? (width, height)
                : null;
    }

    public async Task<StreamSizeEstimate?> EstimateStreamSizeAsync(Uri m3u8Uri, CancellationToken cancellationToken)
    {
        try
        {
            if (await ReadMediaPlaylistAsync(m3u8Uri, cancellationToken) is not { } playlist)
            {
                return null;
            }

            List<string> segments = Segments(playlist.Lines);
            if (segments.Count == 0)
            {
                return null;
            }

            long? estimatedBytes = await EstimateTotalBytesAsync(
                segments, playlist.Uri, m3u8Uri, cancellationToken);

            if (estimatedBytes is null)
            {
                return null;
            }

            double totalDurationSeconds = ParseTotalDuration(playlist.Lines);

            return new StreamSizeEstimate(estimatedBytes.Value, totalDurationSeconds);
        }
#pragma warning disable CA1031 // Return null on any failure
        // HttpClient.Timeout surfaces as TaskCanceledException without the caller's token being cancelled, so filter on the token, not the exception type.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Could not estimate stream size for playlist {PlaylistUri}", m3u8Uri);
            return null;
        }
    }

    public async Task<double?> ReadStreamDurationAsync(Uri m3u8Uri, CancellationToken cancellationToken)
    {
        try
        {
            if (await ReadMediaPlaylistAsync(m3u8Uri, cancellationToken) is not { } playlist
                || Segments(playlist.Lines).Count == 0)
            {
                return null;
            }

            return ParseTotalDuration(playlist.Lines);
        }
#pragma warning disable CA1031 // An unreadable playlist only means the download is not trimmed
        // HttpClient.Timeout surfaces as TaskCanceledException without the caller's token being cancelled, so filter on the token, not the exception type.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Could not read stream duration from playlist {PlaylistUri}", m3u8Uri);
            return null;
        }
    }

    // FFmpeg downloads the highest-bandwidth variant of a master playlist, so its media playlist describes the file.
    private async Task<(Uri Uri, string[] Lines)?> ReadMediaPlaylistAsync(Uri m3u8Uri, CancellationToken cancellationToken)
    {
        using HttpResponseMessage getResponse = await httpClient.GetAsync(m3u8Uri, cancellationToken);
        if (!getResponse.IsSuccessStatusCode)
        {
            return null;
        }

        string content = await getResponse.Content.ReadAsStringAsync(cancellationToken);
        string[] lines = content.Split('\n');

        if (!lines.Any(line => line.TrimStart().StartsWith(MasterPlaylistMarker, StringComparison.Ordinal)))
        {
            return (m3u8Uri, lines);
        }

        string? variantUrl = ExtractHighestBandwidthVariantUrl(lines);
        if (variantUrl is null)
        {
            return null;
        }

        Uri variantUri = new(m3u8Uri, variantUrl);
        if (variantUri.Host != m3u8Uri.Host || variantUri.Scheme != "https")
        {
            return null;
        }

        using HttpResponseMessage variantResponse = await httpClient.GetAsync(variantUri, cancellationToken);
        if (!variantResponse.IsSuccessStatusCode)
        {
            return null;
        }

        string mediaContent = await variantResponse.Content.ReadAsStringAsync(cancellationToken);
        return (variantUri, mediaContent.Split('\n'));
    }

    private static List<string> Segments(string[] mediaLines) => [.. mediaLines
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && !line.StartsWith('#', StringComparison.Ordinal))];

    private async Task<long?> EstimateTotalBytesAsync(
        List<string> segments, Uri mediaPlaylistUri, Uri m3u8Uri, CancellationToken cancellationToken)
    {
        long? firstSize = await GetSegmentSizeAsync(segments[0], mediaPlaylistUri, m3u8Uri, cancellationToken);
        if (firstSize is null)
        {
            return null;
        }

        if (segments.Count == 1)
        {
            return firstSize.Value;
        }

        long? lastSize = await GetSegmentSizeAsync(segments[^1], mediaPlaylistUri, m3u8Uri, cancellationToken);
        if (lastSize is null)
        {
            return null;
        }

        return (firstSize.Value * (segments.Count - 1)) + lastSize.Value;
    }

    private async Task<long?> GetSegmentSizeAsync(
        string segment, Uri mediaPlaylistUri, Uri m3u8Uri, CancellationToken cancellationToken)
    {
        Uri segmentUri = new(mediaPlaylistUri, segment);

        if (segmentUri.Host != m3u8Uri.Host || segmentUri.Scheme != "https")
        {
            return null;
        }

        using HttpRequestMessage headRequest = new(HttpMethod.Head, segmentUri);
        using HttpResponseMessage headResponse = await httpClient.SendAsync(headRequest, cancellationToken);

        long? contentLength = headResponse.Content.Headers.ContentLength;
        return contentLength is > 0 ? contentLength.Value : null;
    }

    private static double ParseTotalDuration(string[] mediaLines)
    {
        double total = 0;

        foreach (string line in mediaLines)
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith(ExtInfMarker, StringComparison.Ordinal))
            {
                continue;
            }

            string durationPart = trimmed[ExtInfMarker.Length..];
            int commaIndex = durationPart.IndexOf(',', StringComparison.Ordinal);
            if (commaIndex >= 0)
            {
                durationPart = durationPart[..commaIndex];
            }

            if (double.TryParse(durationPart, CultureInfo.InvariantCulture, out double duration))
            {
                total += duration;
            }
        }

        return total;
    }

    private static string? ExtractHighestBandwidthVariantUrl(string[] lines)
    {
        string? bestVariantUrl = null;
        long highestBandwidth = -1;
        bool hasBandwidth = false;

        for (int i = 0; i < lines.Length - 1; i++)
        {
            string trimmedLine = lines[i].TrimStart();
            if (!trimmedLine.StartsWith(MasterPlaylistMarker, StringComparison.Ordinal))
            {
                continue;
            }

            string candidate = lines[i + 1].Trim();
            if (candidate.Length == 0 || candidate.StartsWith('#', StringComparison.Ordinal))
            {
                continue;
            }

            Match match = BandwidthPattern().Match(trimmedLine);
            if (match.Success && long.TryParse(match.Groups[1].Value, out long bandwidth))
            {
                hasBandwidth = true;
                if (bandwidth > highestBandwidth)
                {
                    highestBandwidth = bandwidth;
                    bestVariantUrl = candidate;
                }
            }
            else if (!hasBandwidth)
            {
                bestVariantUrl = candidate;
            }
        }

        return bestVariantUrl;
    }

    // RFC 8216 section 4.3.4.2: RESOLUTION is a decimal-resolution, CODECS a quoted comma-separated list.
    [GeneratedRegex(@"[:,]RESOLUTION=(\d+)x(\d+)(?=,|$)")]
    private static partial Regex ResolutionPattern();

    [GeneratedRegex(@"[:,]CODECS=""([^""]*)""")]
    private static partial Regex CodecsPattern();

    [GeneratedRegex(@"BANDWIDTH=(\d+)")]
    private static partial Regex BandwidthPattern();
}
