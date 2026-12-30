using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Downloads.MisplacedFiles;

/// <summary>
/// Which RÚV episodes of one TVDB series to download again so that no file is replaced before its own
/// episode is back at its new number (ADR 0018).
/// </summary>
/// <remarks>
/// A file is misplaced when Sonarr holds a <c>RUV</c> file at a slot (season and number), the newest
/// Complete item recording that slot was for TVDB id T, and Sonarr now lists the slot under another id.
/// The mover is the RÚV episode linked to T; the taker is the one linked to the id now at the old slot.
/// An English-subtitled mover or taker gives way to its available plain version.
/// Slots are Sonarr's numbering, never TVDB's.
/// </remarks>
internal static class MisplacedFileOrder
{
    private const string RuvReleaseGroup = "RUV";

    public static IReadOnlyList<Redownload> Next(
        IReadOnlyCollection<RuvEpisode> episodes,
        IReadOnlyCollection<DownloadQueueItem> items,
        IReadOnlyCollection<SonarrEpisode> sonarrEpisodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(sonarrEpisodes);

        Series series = new(episodes, items, sonarrEpisodes);
        Dictionary<DownloadQueueItem, MisplacedFile> misplaced = series.FindMisplacedFiles();

        Requests requests = new();
        List<MisplacedFile> waitingMovers = [];

        foreach (MisplacedFile file in misplaced.Values)
        {
            if (series.IsConfirmedAfter(file.Mover, file.Item))
            {
                if (file.Item.TakerRedownloadQueuedAt is not null)
                {
                    continue;
                }

                foreach (RuvEpisode taker in file.Takers.Where(t =>
                    !series.IsConfirmedAfter(t, file.Item) && series.CanReplaceAll(t, misplaced)))
                {
                    requests.AddTaker(taker, file.Item);
                }
            }
            else if (file.Item.MoverRedownloadQueuedAt is null)
            {
                if (series.CanReplaceAll(file.Mover, misplaced))
                {
                    requests.AddMover(file.Mover, file.Item);
                }
                else
                {
                    waitingMovers.Add(file);
                }
            }
        }

        foreach (MisplacedFile file in BreakSwaps(series, misplaced, waitingMovers, requests))
        {
            requests.AddMover(file.Mover, file.Item);
        }

        return requests.ToList();
    }

    /// <summary>The ids of the Sonarr episode files that are misplaced files.</summary>
    public static IReadOnlySet<int> MisplacedEpisodeFileIds(
        IReadOnlyCollection<RuvEpisode> episodes,
        IReadOnlyCollection<DownloadQueueItem> items,
        IReadOnlyCollection<SonarrEpisode> sonarrEpisodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(sonarrEpisodes);

        Series series = new(episodes, items, sonarrEpisodes);
        return series.FindMisplacedFiles().Values
            .SelectMany(file => file.TakenSlots)
            .Select(series.EpisodeFileIdAt)
            .OfType<int>()
            .ToHashSet();
    }

    // Movers whose new slots all hold each other's misplaced files have swapped numbers, so none of them
    // can wait for another. Each such cycle starts with the mover first run earliest; the rest follow the
    // normal rule as each import is confirmed.
    private static IEnumerable<MisplacedFile> BreakSwaps(
        Series series,
        Dictionary<DownloadQueueItem, MisplacedFile> misplaced,
        List<MisplacedFile> waitingMovers,
        Requests requests)
    {
        Dictionary<MisplacedFile, List<MisplacedFile>> blockers = [];
        foreach (MisplacedFile file in waitingMovers)
        {
            if (requests.Contains(file.Mover))
            {
                continue;
            }

            if (series.BlockingMisplacedFiles(file.Mover, misplaced) is { } blocking)
            {
                blockers[file] = blocking;
            }
        }

        // A mover also blocked by a file outside the candidates is not in a swap, and neither is anything
        // it blocks; remove them until only movers blocked solely by each other remain.
        bool removed = true;
        while (removed)
        {
            removed = false;
            foreach (MisplacedFile file in blockers.Where(pair => pair.Value.Any(b => !blockers.ContainsKey(b))).Select(pair => pair.Key).ToList())
            {
                blockers.Remove(file);
                removed = true;
            }
        }

        foreach (List<MisplacedFile> cycle in StronglyConnected(blockers).Where(c => c.Count > 1))
        {
            yield return cycle
                .OrderBy(f => f.Mover.FirstRun)
                .ThenBy(f => f.Item.Created)
                .First();
        }
    }

    // Tarjan's algorithm; the graphs here are one series' misplaced files, so recursion depth is small.
    private static List<List<MisplacedFile>> StronglyConnected(Dictionary<MisplacedFile, List<MisplacedFile>> edges)
    {
        Dictionary<MisplacedFile, int> index = [];
        Dictionary<MisplacedFile, int> lowLink = [];
        Stack<MisplacedFile> stack = new();
        HashSet<MisplacedFile> onStack = [];
        List<List<MisplacedFile>> components = [];
        int next = 0;

        void Visit(MisplacedFile node)
        {
            index[node] = lowLink[node] = next++;
            stack.Push(node);
            onStack.Add(node);

            foreach (MisplacedFile target in edges[node])
            {
                if (!index.TryGetValue(target, out int targetIndex))
                {
                    Visit(target);
                    lowLink[node] = Math.Min(lowLink[node], lowLink[target]);
                }
                else if (onStack.Contains(target))
                {
                    lowLink[node] = Math.Min(lowLink[node], targetIndex);
                }
            }

            if (lowLink[node] != index[node])
            {
                return;
            }

            List<MisplacedFile> component = [];
            MisplacedFile member;
            do
            {
                member = stack.Pop();
                onStack.Remove(member);
                component.Add(member);
            }
            while (member != node);

            components.Add(component);
        }

        foreach (MisplacedFile node in edges.Keys.Where(n => !index.ContainsKey(n)).ToList())
        {
            Visit(node);
        }

        return components;
    }

    private readonly record struct Slot(int Season, int Number);

    private sealed record MisplacedFile(
        DownloadQueueItem Item,
        RuvEpisode Mover,
        IReadOnlyList<RuvEpisode> Takers,
        IReadOnlyList<Slot> TakenSlots);

    private sealed class Series
    {
        private readonly IReadOnlyCollection<RuvEpisode> _episodes;
        private readonly IReadOnlyCollection<DownloadQueueItem> _items;
        private readonly Dictionary<int, SonarrEpisode> _sonarrByTvdbId = [];
        private readonly Dictionary<Slot, SonarrEpisode> _sonarrBySlot = [];
        private readonly Dictionary<int, RuvEpisode> _episodeByTvdbId = [];
        private readonly Dictionary<Slot, DownloadQueueItem> _newestBySlot = [];

        public Series(
            IReadOnlyCollection<RuvEpisode> episodes,
            IReadOnlyCollection<DownloadQueueItem> items,
            IReadOnlyCollection<SonarrEpisode> sonarrEpisodes)
        {
            _episodes = episodes;
            _items = items;

            foreach (SonarrEpisode sonarrEpisode in sonarrEpisodes.Where(e => e.TvdbId != 0))
            {
                _sonarrByTvdbId.TryAdd(sonarrEpisode.TvdbId, sonarrEpisode);
                _sonarrBySlot.TryAdd(new Slot(sonarrEpisode.SeasonNumber, sonarrEpisode.EpisodeNumber), sonarrEpisode);
            }

            foreach (RuvEpisode episode in episodes.OrderBy(e => e.FirstRun))
            {
                foreach (TvdbEpisode link in episode.TvdbEpisodes)
                {
                    _episodeByTvdbId.TryAdd(link.TvdbId, episode);
                }
            }

            foreach (DownloadQueueItem item in items.Where(i => i.Status == DownloadQueueStatus.Complete))
            {
                foreach (ImportedEpisode imported in item.ImportedEpisodes)
                {
                    Slot slot = SlotOf(imported);
                    if (!_newestBySlot.TryGetValue(slot, out DownloadQueueItem? newest) || item.Created > newest.Created)
                    {
                        _newestBySlot[slot] = item;
                    }
                }
            }
        }

        public Dictionary<DownloadQueueItem, MisplacedFile> FindMisplacedFiles()
        {
            Dictionary<DownloadQueueItem, MisplacedFile> misplaced = [];
            foreach (DownloadQueueItem item in _newestBySlot.Values.Distinct())
            {
                if (ToMisplacedFile(item) is { } file)
                {
                    misplaced[item] = file;
                }
            }

            return misplaced;
        }

        private MisplacedFile? ToMisplacedFile(DownloadQueueItem item)
        {
            HashSet<int> recordedIds = [.. item.ImportedEpisodes.Select(e => e.TvdbId)];

            // An id Sonarr does not list yet has no current slot to compare; it is judged once Sonarr lists it.
            if (!recordedIds.All(_sonarrByTvdbId.ContainsKey))
            {
                return null;
            }

            HashSet<Slot> recordedSlots = [.. item.ImportedEpisodes.Select(SlotOf)];
            HashSet<Slot> currentSlots = [.. recordedIds.Select(id => SlotOf(_sonarrByTvdbId[id]))];
            if (recordedSlots.SetEquals(currentSlots))
            {
                return null;
            }

            List<Slot> takenSlots = [.. recordedSlots.Where(slot =>
                _newestBySlot[slot] == item
                && HoldsRuvFile(slot)
                && !recordedIds.Contains(_sonarrBySlot[slot].TvdbId))];
            if (takenSlots.Count == 0)
            {
                return null;
            }

            // The mover is the RÚV episode linked to the recorded id; one already gone from RÚV leaves the file alone.
            RuvEpisode? mover = item.Episode.TvdbEpisodes.Any(l => recordedIds.Contains(l.TvdbId))
                ? item.Episode
                : item.ImportedEpisodes
                    .Select(e => EpisodeFor(e.TvdbId))
                    .FirstOrDefault(e => e is not null);
            if (mover is null)
            {
                return null;
            }

            mover = Preferred(mover);

            List<RuvEpisode> takers = [.. takenSlots
                .Select(slot => EpisodeFor(_sonarrBySlot[slot].TvdbId))
                .OfType<RuvEpisode>()
                .Where(e => e != mover)
                .Distinct()];

            return new MisplacedFile(item, mover, takers, takenSlots);
        }

        private RuvEpisode? EpisodeFor(int tvdbId) =>
            _episodeByTvdbId.TryGetValue(tvdbId, out RuvEpisode? episode) ? Preferred(episode) : null;

        private RuvEpisode Preferred(RuvEpisode episode) =>
            VersionPreference.PlainVersionFor(episode, _episodes) ?? episode;

        // Either version's import puts the episode at its number, so a preference that changes between two runs
        // never leaves a taker waiting for the other version.
        public bool IsConfirmedAfter(RuvEpisode episode, DownloadQueueItem misplacedItem) =>
            _episodes
                .Where(x => x == episode || x.IsPlainVersionOf(episode) || episode.IsPlainVersionOf(x))
                .Any(x => IsVersionConfirmedAfter(x, misplacedItem));

        // Confirmed at its current number: an import after the misplaced file's, finished and recording every
        // slot Sonarr now lists the episode under.
        private bool IsVersionConfirmedAfter(RuvEpisode episode, DownloadQueueItem misplacedItem)
        {
            if (CurrentSlots(episode) is not { } slots)
            {
                return false;
            }

            return _items.Any(x => x.Episode == episode
                && x.Status == DownloadQueueStatus.Complete
                && x.AwaitingImportSince is null
                && x.Created > misplacedItem.Created
                && slots.All(slot => x.ImportedEpisodes.Any(e => SlotOf(e) == slot)));
        }

        public bool CanReplaceAll(RuvEpisode episode, Dictionary<DownloadQueueItem, MisplacedFile> misplaced) =>
            CurrentSlots(episode) is { } slots && slots.All(slot => CanReplace(slot, episode, misplaced));

        // The misplaced files that keep the episode from being queued, or null when something else does,
        // such as a file from another source.
        public List<MisplacedFile>? BlockingMisplacedFiles(RuvEpisode episode, Dictionary<DownloadQueueItem, MisplacedFile> misplaced)
        {
            if (CurrentSlots(episode) is not { } slots)
            {
                return null;
            }

            List<MisplacedFile> blocking = [];
            foreach (Slot slot in slots.Where(s => !CanReplace(s, episode, misplaced)))
            {
                if (!HoldsRuvFile(slot)
                    || !_newestBySlot.TryGetValue(slot, out DownloadQueueItem? owner)
                    || !misplaced.TryGetValue(owner, out MisplacedFile? file))
                {
                    return null;
                }

                blocking.Add(file);
            }

            return blocking.Count == 0 ? null : blocking;
        }

        // A slot may be overwritten when it has no file, holds the episode's own file, or holds a misplaced
        // file whose own episode is already confirmed at its new number. Any other file can be the only copy.
        private bool CanReplace(Slot slot, RuvEpisode episode, Dictionary<DownloadQueueItem, MisplacedFile> misplaced)
        {
            SonarrEpisode atSlot = _sonarrBySlot[slot];
            if (!atSlot.HasFile)
            {
                return true;
            }

            if (!HoldsRuvFile(slot) || !_newestBySlot.TryGetValue(slot, out DownloadQueueItem? owner))
            {
                return false;
            }

            if (owner.ImportedEpisodes.Any(e => SlotOf(e) == slot && episode.TvdbEpisodes.Any(l => l.TvdbId == e.TvdbId)))
            {
                return true;
            }

            return misplaced.TryGetValue(owner, out MisplacedFile? file) && IsConfirmedAfter(file.Mover, owner);
        }

        private List<Slot>? CurrentSlots(RuvEpisode episode)
        {
            List<Slot> slots = [];
            foreach (TvdbEpisode link in episode.TvdbEpisodes)
            {
                if (!_sonarrByTvdbId.TryGetValue(link.TvdbId, out SonarrEpisode? sonarrEpisode))
                {
                    return null;
                }

                slots.Add(SlotOf(sonarrEpisode));
            }

            return slots.Count == 0 ? null : slots;
        }

        public int? EpisodeFileIdAt(Slot slot) =>
            _sonarrBySlot.TryGetValue(slot, out SonarrEpisode? atSlot) ? atSlot.EpisodeFile?.Id ?? atSlot.EpisodeFileId : null;

        private bool HoldsRuvFile(Slot slot) =>
            _sonarrBySlot.TryGetValue(slot, out SonarrEpisode? atSlot)
            && atSlot.HasFile
            && string.Equals(atSlot.EpisodeFile?.ReleaseGroup, RuvReleaseGroup, StringComparison.Ordinal);

        private static Slot SlotOf(ImportedEpisode imported) => new(imported.SeasonNumber, imported.EpisodeNumber);

        private static Slot SlotOf(SonarrEpisode sonarrEpisode) => new(sonarrEpisode.SeasonNumber, sonarrEpisode.EpisodeNumber);
    }

    private sealed class Requests
    {
        private readonly List<RuvEpisode> _order = [];
        private readonly Dictionary<RuvEpisode, (List<DownloadQueueItem> MoverOf, List<DownloadQueueItem> TakerOf)> _byEpisode = [];

        public bool Contains(RuvEpisode episode) => _byEpisode.ContainsKey(episode);

        public void AddMover(RuvEpisode episode, DownloadQueueItem misplacedItem) => For(episode).MoverOf.Add(misplacedItem);

        public void AddTaker(RuvEpisode episode, DownloadQueueItem misplacedItem) => For(episode).TakerOf.Add(misplacedItem);

        public List<Redownload> ToList() =>
            [.. _order.Select(e => new Redownload(e, _byEpisode[e].MoverOf, _byEpisode[e].TakerOf))];

        private (List<DownloadQueueItem> MoverOf, List<DownloadQueueItem> TakerOf) For(RuvEpisode episode)
        {
            if (!_byEpisode.TryGetValue(episode, out (List<DownloadQueueItem> MoverOf, List<DownloadQueueItem> TakerOf) entry))
            {
                entry = ([], []);
                _byEpisode[episode] = entry;
                _order.Add(episode);
            }

            return entry;
        }
    }
}
