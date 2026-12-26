namespace Ruvarr.Infrastructure.Ruv;

public interface IRuvStreamInspector
{
    Task<StreamSizeEstimate?> EstimateStreamSizeAsync(Uri m3u8Uri, CancellationToken cancellationToken);

    /// <summary>The sum of the segment lengths of the playlist FFmpeg downloads, or null when it can't be read.</summary>
    Task<double?> ReadStreamDurationAsync(Uri m3u8Uri, CancellationToken cancellationToken);

    Task<StreamFormat> ReadStreamFormatAsync(Uri m3u8Uri, CancellationToken cancellationToken);
}
