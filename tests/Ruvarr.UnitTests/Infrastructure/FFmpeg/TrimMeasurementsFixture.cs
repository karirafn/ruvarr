using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg;

// Measured with FFmpeg on RÚV streams of 220 episodes from 220 programs; the expected cuts were checked by eye.
internal static class TrimMeasurementsFixture
{
    private const string ResourceName = "Ruvarr.UnitTests.Infrastructure.FFmpeg.Fixtures.trim-measurements.json";

    private static readonly Lazy<IReadOnlyList<Entry>> All = new(Load);

    public static IReadOnlyList<Entry> Entries => All.Value;

    public static Entry Find(string program, string title) =>
        Entries.Single(e => e.Program == program && e.Title == title);

    private static List<Entry> Load()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return JsonSerializer.Deserialize<List<Entry>>(stream)
            ?? throw new InvalidOperationException("The trim measurements fixture is empty.");
    }

    internal sealed record Entry(
        [property: JsonPropertyName("program")] string Program,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("set")] string Set,
        [property: JsonPropertyName("listedSeconds")] double ListedSeconds,
        [property: JsonPropertyName("streamSeconds")] double StreamSeconds,
        [property: JsonPropertyName("start")] StartEdge Start,
        [property: JsonPropertyName("end")] EndEdge End,
        [property: JsonPropertyName("startCutIsShowContent")] bool StartCutIsShowContent,
        [property: JsonPropertyName("expected")] Expected Expected)
    {
        public EdgeMeasurements ToMeasurements() => new(
            Start.SceneCuts,
            [.. Start.Silences.Select(s => new Silence(s[0], s[1]))],
            Start.Motion,
            End.SceneCuts,
            [.. End.Silences.Select(s => new Silence(s[0], s[1]))]);

        public override string ToString() => $"{Program} / {Title}";
    }

    internal sealed record StartEdge(
        [property: JsonPropertyName("sceneCuts")] double[] SceneCuts,
        [property: JsonPropertyName("silences")] double[][] Silences,
        [property: JsonPropertyName("motion")] double? Motion);

    internal sealed record EndEdge(
        [property: JsonPropertyName("sceneCuts")] double[] SceneCuts,
        [property: JsonPropertyName("silences")] double[][] Silences);

    internal sealed record Expected(
        [property: JsonPropertyName("startCut")] double? StartCut,
        [property: JsonPropertyName("endCut")] double? EndCut);
}
