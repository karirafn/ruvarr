using System.Globalization;

namespace Ruvarr.Infrastructure.Sonarr.Models;

/// <summary>
/// What Sonarr read from a file: <paramref name="RunTime"/> as Sonarr's MediaInfoFormatter.FormatRunTime writes it
/// ("m:ss" or "h:mm:ss", whole seconds) and <paramref name="Resolution"/> as "WxH".
/// </summary>
internal sealed record class SonarrMediaInfo(string? RunTime, string? Resolution)
{
    public int? RunTimeSeconds
    {
        get
        {
            if (string.IsNullOrWhiteSpace(RunTime))
            {
                return null;
            }

            string[] parts = RunTime.Split(':');
            if (parts.Length is < 2 or > 3)
            {
                return null;
            }

            int total = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                {
                    return null;
                }

                // Every part after the first counts up to 59.
                if (i > 0 && value > 59)
                {
                    return null;
                }

                total = (total * 60) + value;
            }

            return total;
        }
    }

    public (int Width, int Height)? Dimensions
    {
        get
        {
            string[]? parts = Resolution?.Split('x');
            return parts is { Length: 2 }
                && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
                && width > 0
                && height > 0
                    ? (width, height)
                    : null;
        }
    }
}
