using Ruvarr.Activity;
using Ruvarr.Contracts;

namespace Ruvarr.Programs;

// What a page's refresh button shows for each program. A program stays busy from the click until
// it has left the RÚV sync queue and the refresh run, and, after it leaves the run, until the page
// calls Finish once its data is reloaded. A page calls it only on its renderer's dispatcher.
internal sealed class ProgramRefreshButtonState
{
    private readonly HashSet<int> _requested = [];
    private readonly HashSet<int> _finishing = [];
    private Dictionary<int, ProgramRefreshStatus> _queue = [];
    private RefreshingPrograms _refreshing = RefreshingPrograms.None;

    public ProgramRefreshStatus? StatusOf(int ruvId)
    {
        if (_queue.TryGetValue(ruvId, out ProgramRefreshStatus status))
        {
            return status;
        }

        if (_refreshing.Contains(ruvId) || _finishing.Contains(ruvId))
        {
            return ProgramRefreshStatus.Processing;
        }

        return _requested.Contains(ruvId) ? ProgramRefreshStatus.Pending : null;
    }

    // Shows the program as pending until the queue or the refresh run reports it.
    public void Request(int ruvId) => _requested.Add(ruvId);

    // Finished holds the programs that have just left the refresh run; each stays busy until Finish.
    public ProgramRefreshButtonUpdate Update(IEnumerable<ProgramRefreshQueueItemSummary> queue, RefreshingPrograms refreshing)
    {
        Dictionary<int, ProgramRefreshStatus> queued = queue.ToDictionary(x => x.RuvId, x => x.Status);
        bool changed = !refreshing.Equals(_refreshing)
            || queued.Count != _queue.Count
            || queued.Any(x => !_queue.TryGetValue(x.Key, out ProgramRefreshStatus status) || status != x.Value);

        IReadOnlyList<int> finished = _refreshing.LeftIn(refreshing);
        _queue = queued;
        _refreshing = refreshing;
        _finishing.UnionWith(finished);
        changed |= _requested.RemoveWhere(id => queued.ContainsKey(id) || refreshing.Contains(id)) > 0;
        return new ProgramRefreshButtonUpdate(changed, finished);
    }

    public void Finish(IEnumerable<int> ruvIds) => _finishing.ExceptWith(ruvIds);
}

internal readonly record struct ProgramRefreshButtonUpdate(bool Changed, IReadOnlyList<int> Finished);
