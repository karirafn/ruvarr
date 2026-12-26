namespace Ruvarr.Infrastructure.Ruv;

public sealed record StreamFormat
{
    private StreamFormat(string? resolutionTag, string? codecTag)
    {
        ResolutionTag = resolutionTag;
        CodecTag = codecTag;
    }

    public static StreamFormat Unknown { get; } = new(null, null);

    public string? ResolutionTag { get; }

    public string? CodecTag { get; }

    // Lowest first, so a higher index is a sharper picture; null when the resolution is unknown.
    public int? ResolutionRank => ResolutionTag is null ? null : Array.IndexOf(ResolutionTagsLowestFirst, ResolutionTag);

    private static readonly string[] ResolutionTagsLowestFirst = ["480p", "576p", "720p", "1080p", "2160p"];

    public static StreamFormat FromVariant((int Width, int Height)? resolution, string? codecs) =>
        new(resolution is { } r ? ResolutionTagFor(r.Width, r.Height) : null, CodecTagFor(codecs));

    // Mirrors Sonarr's AugmentQualityFromMediaInfo, so a letterboxed 1920x800 still reads as 1080p.
    private static string ResolutionTagFor(int width, int height) => (width, height) switch
    {
        ( >= 3200, _) or (_, >= 2100) => "2160p",
        ( >= 1800, _) or (_, >= 1000) => "1080p",
        ( >= 1200, _) or (_, >= 700) => "720p",
        ( >= 1000, _) or (_, >= 560) => "576p",
        _ => "480p",
    };

    private static string? CodecTagFor(string? codecs)
    {
        if (string.IsNullOrWhiteSpace(codecs))
        {
            return null;
        }

        foreach (string entry in codecs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.StartsWith("avc1", StringComparison.Ordinal) || entry.StartsWith("avc3", StringComparison.Ordinal))
            {
                return "H.264";
            }

            if (entry.StartsWith("hvc1", StringComparison.Ordinal) || entry.StartsWith("hev1", StringComparison.Ordinal))
            {
                return "H.265";
            }
        }

        return null;
    }
}
