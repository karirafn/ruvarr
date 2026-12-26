using System.Globalization;
using System.Text.RegularExpressions;

namespace Ruvarr.Infrastructure.FFmpeg;

internal static partial class FfmpegSignalStatsParser
{
    [GeneratedRegex(@"^lavfi\.signalstats\.YDIF=(\d+\.?\d*)$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex YdifPattern();

    public static double? TryParseYdif(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        Match match = YdifPattern().Match(line.Trim());
        return match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : null;
    }
}
