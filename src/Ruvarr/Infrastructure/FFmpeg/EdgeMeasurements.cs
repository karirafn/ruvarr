namespace Ruvarr.Infrastructure.FFmpeg;

internal sealed record Silence(double Start, double End);

/// <summary>
/// What the first and last <see cref="TrimRule.WindowSeconds"/> seconds of a file show. End times count from
/// the start of the last window.
/// </summary>
internal sealed record EdgeMeasurements(
    IReadOnlyList<double> StartSceneCuts,
    IReadOnlyList<Silence> StartSilences,
    double? StartMotion,
    IReadOnlyList<double> EndSceneCuts,
    IReadOnlyList<Silence> EndSilences);
