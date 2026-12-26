using System.Globalization;
using System.Text.Json;

namespace Ruvarr.Infrastructure.FFmpeg;

internal sealed record MediaProbe(
    string? VideoCodec,
    double? VideoStart,
    bool HasAudio,
    double? AudioStart,
    bool HasSubtitles,
    double? Duration);

internal static class FfprobeOutputParser
{
    /// <summary>Reads <c>-show_entries stream=codec_type,codec_name,start_time:format=duration -of json</c>.</summary>
    public static MediaProbe ParseStreams(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        List<JsonElement> streams = root.TryGetProperty("streams", out JsonElement array) && array.ValueKind == JsonValueKind.Array
            ? [.. array.EnumerateArray()]
            : [];

        JsonElement? video = FirstOfType(streams, "video");
        JsonElement? audio = FirstOfType(streams, "audio");

        return new MediaProbe(
            VideoCodec: video is { } v && v.TryGetProperty("codec_name", out JsonElement codec) ? codec.GetString() : null,
            VideoStart: video is { } vs ? ReadNumber(vs, "start_time") : null,
            HasAudio: audio is not null,
            AudioStart: audio is { } a ? ReadNumber(a, "start_time") : null,
            HasSubtitles: FirstOfType(streams, "subtitle") is not null,
            Duration: root.TryGetProperty("format", out JsonElement format) ? ReadNumber(format, "duration") : null);
    }

    /// <summary>Reads <c>-show_entries packet=pts_time,flags -of csv=p=0</c> lines such as <c>12.480000,K__</c>.</summary>
    public static double? FindKeyframeAtOrAfter(IEnumerable<string> packetLines, double time, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(packetLines);

        foreach (string line in packetLines)
        {
            string[] fields = line.Trim().Split(',');
            if (fields.Length < 2
                || !fields[1].Contains('K', StringComparison.Ordinal)
                || !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double pts))
            {
                continue;
            }

            if (pts >= time - tolerance)
            {
                return pts;
            }
        }

        return null;
    }

    private static JsonElement? FirstOfType(List<JsonElement> streams, string type)
    {
        foreach (JsonElement stream in streams)
        {
            if (stream.TryGetProperty("codec_type", out JsonElement codecType) && codecType.GetString() == type)
            {
                return stream;
            }
        }

        return null;
    }

    // ffprobe writes numbers as strings, and "N/A" when it has none.
    private static double? ReadNumber(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                ? number
                : null;
}
