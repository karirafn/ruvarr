using Ruvarr.Contracts;

namespace Ruvarr.Programs.Components;

/// <summary>The strip's colours, in the order the totals list them.</summary>
internal enum EpisodeStripKind
{
    InLibrary,
    Downloading,
    Missing,
    Failed,
    NotInLibrary,
    NotOnRuv,
}

internal sealed record EpisodeStripSegment(EpisodeStripKind Kind, int? Percent, string Tooltip, string? EpisodeRuvId)
{
    public static EpisodeStripSegment NotOnRuv(string tooltip) => new(EpisodeStripKind.NotOnRuv, null, tooltip, null);
}

internal sealed record EpisodeStripBlock(EpisodeStripKind Kind, int Count, int? Percent, string Tooltip);

internal sealed record EpisodeStripTotal(EpisodeStripKind Kind, int Count)
{
    public string Text => $"{Count} {EpisodeStripLayout.LabelOf(Kind)}";
}

/// <summary>
/// One segment per episode of the season. When RÚV states a season length M of at least the available count,
/// episodes sit at their title's number N and the places no episode takes are not on RÚV; otherwise the order is
/// first run and every segment is an episode.
/// </summary>
internal sealed class EpisodeStripLayout
{
    /// <summary>Above this many segments, neighbours of one kind merge so the strip stays legible on a phone.</summary>
    public const int MergeThreshold = 100;

    private EpisodeStripLayout(int availableCount, int? statedSeasonLength, IReadOnlyList<EpisodeStripSegment> segments)
    {
        AvailableCount = availableCount;
        StatedSeasonLength = statedSeasonLength;
        Segments = segments;
        Blocks = segments.Count > MergeThreshold ? Merge(segments) : [.. segments.Select(s => new EpisodeStripBlock(s.Kind, 1, s.Percent, s.Tooltip))];
        Totals = [.. segments
            .GroupBy(s => s.Kind)
            .OrderBy(g => g.Key)
            .Select(g => new EpisodeStripTotal(g.Key, g.Count()))];
    }

    public int AvailableCount { get; }

    /// <summary>M when RÚV states more episodes than are available; null otherwise.</summary>
    public int? StatedSeasonLength { get; }

    public IReadOnlyList<EpisodeStripSegment> Segments { get; }

    public IReadOnlyList<EpisodeStripBlock> Blocks { get; }

    public IReadOnlyList<EpisodeStripTotal> Totals { get; }

    public bool HasStrip => Segments.Count > 1;

    public string Label => StatedSeasonLength is { } stated
        ? $"{AvailableCount} of {stated} episodes on RÚV"
        : $"{AvailableCount} {EpisodeNoun(AvailableCount)} on RÚV";

    public static string EpisodeNoun(int count) => count == 1 ? "episode" : "episodes";

    public static EpisodeStripLayout For(IReadOnlyList<EpisodeSummary> episodes, int? statedSeasonLength, DownloadProgress? downloadProgress, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(episodes);

        List<EpisodeSummary> byFirstRun = [.. episodes.OrderBy(e => e.FirstRun)];
        int? stated = statedSeasonLength is { } m && m > episodes.Count ? m : null;

        if (statedSeasonLength is not { } seasonLength || seasonLength < episodes.Count)
        {
            return new(episodes.Count, stated, [.. byFirstRun.Select(e => EpisodeSegment(e, null, downloadProgress, nowUtc))]);
        }

        HashSet<int> usableNumbers = [.. episodes
            .Select(e => e.RuvEpisodeNumber)
            .OfType<int>()
            .Where(n => n >= 1 && n <= seasonLength)
            .GroupBy(n => n)
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)];

        if (usableNumbers.Count == 0)
        {
            return new(episodes.Count, stated, [.. byFirstRun.Select(e => EpisodeSegment(e, null, downloadProgress, nowUtc))]);
        }

        EpisodeStripSegment?[] slots = new EpisodeStripSegment?[seasonLength];
        foreach (EpisodeSummary episode in byFirstRun.Where(e => e.RuvEpisodeNumber is { } n && usableNumbers.Contains(n)))
        {
            int number = episode.RuvEpisodeNumber!.Value;
            slots[number - 1] = EpisodeSegment(episode, number, downloadProgress, nowUtc);
        }

        Queue<EpisodeSummary> unnumbered = new(byFirstRun.Where(e => e.RuvEpisodeNumber is not { } n || !usableNumbers.Contains(n)));
        // Unless every episode has a usable number, which places are free is a guess, so they name no number.
        bool everyTitleNumbered = unnumbered.Count == 0;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] is not null)
            {
                continue;
            }

            string outline = everyTitleNumbered ? $"Episode {i + 1} · Not on RÚV" : "Not on RÚV";
            slots[i] = unnumbered.TryDequeue(out EpisodeSummary? episode)
                ? EpisodeSegment(episode, null, downloadProgress, nowUtc)
                : EpisodeStripSegment.NotOnRuv(outline);
        }

        return new(episodes.Count, stated, [.. slots.Select(s => s!)]);
    }

    public static string LabelOf(EpisodeStripKind kind) => kind switch
    {
        EpisodeStripKind.InLibrary => "in library",
        EpisodeStripKind.Downloading => "downloading",
        EpisodeStripKind.Missing => "missing",
        EpisodeStripKind.Failed => "failed",
        EpisodeStripKind.NotInLibrary => "not in library",
        EpisodeStripKind.NotOnRuv => "not on RÚV",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static EpisodeStripSegment EpisodeSegment(EpisodeSummary episode, int? placedNumber, DownloadProgress? downloadProgress, DateTime nowUtc)
    {
        LibraryStatusView? status = episode.LibraryStatus?.WithProgress(downloadProgress);
        string words = status?.WordsAt(nowUtc) ?? "Not in library";
        return new EpisodeStripSegment(
            KindOf(status?.Status),
            status?.Status == LibraryStatus.Downloading ? status.Percent : null,
            placedNumber is { } n ? $"Episode {n} · {words}" : words,
            episode.EpisodeRuvId);
    }

    private static EpisodeStripKind KindOf(LibraryStatus? status) => status switch
    {
        LibraryStatus.InLibrary or LibraryStatus.InLibraryViaRuvarr => EpisodeStripKind.InLibrary,
        LibraryStatus.Downloading => EpisodeStripKind.Downloading,
        LibraryStatus.Missing => EpisodeStripKind.Missing,
        LibraryStatus.Failed or LibraryStatus.Exhausted => EpisodeStripKind.Failed,
        LibraryStatus.Pending or LibraryStatus.Importing or LibraryStatus.NotTracked or null => EpisodeStripKind.NotInLibrary,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private static List<EpisodeStripBlock> Merge(IReadOnlyList<EpisodeStripSegment> segments)
    {
        List<EpisodeStripBlock> blocks = [];
        int start = 0;
        for (int i = 1; i <= segments.Count; i++)
        {
            if (i < segments.Count && segments[i].Kind == segments[start].Kind)
            {
                continue;
            }

            int count = i - start;
            EpisodeStripSegment first = segments[start];
            blocks.Add(count == 1
                ? new EpisodeStripBlock(first.Kind, 1, first.Percent, first.Tooltip)
                : new EpisodeStripBlock(first.Kind, count, null, $"{count} × {LabelOf(first.Kind)}"));
            start = i;
        }

        return blocks;
    }
}
