namespace Ruvarr.ProgramRefreshQueue;

internal enum RefreshStep
{
    Ruv,
    Tvdb,
}

internal readonly record struct RefreshStepFailures(bool Ruv, bool Tvdb)
{
    public static RefreshStepFailures None { get; } = new(Ruv: false, Tvdb: false);

    public bool Any => Ruv || Tvdb;

    public RefreshStepFailures With(RefreshStep step) => step switch
    {
        RefreshStep.Ruv => this with { Ruv = true },
        RefreshStep.Tvdb => this with { Tvdb = true },
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
    };

    public static RefreshStepFailures operator |(RefreshStepFailures left, RefreshStepFailures right) =>
        new(left.Ruv || right.Ruv, left.Tvdb || right.Tvdb);
}

// The jobs record a failed step here before marking the program complete in their queue, so a
// refresh run that ends when the queues empty always sees it. Only watched programs are kept,
// so failures of scheduled work neither pile up nor leak into a later refresh.
internal sealed class ProgramRefreshFailures
{
    private readonly Lock _lock = new();
    private readonly Dictionary<int, RefreshStepFailures> _watched = [];

    public void Watch(int ruvId)
    {
        lock (_lock)
        {
            _watched[ruvId] = RefreshStepFailures.None;
        }
    }

    public void Record(int ruvId, RefreshStep step)
    {
        lock (_lock)
        {
            if (_watched.TryGetValue(ruvId, out RefreshStepFailures failures))
            {
                _watched[ruvId] = failures.With(step);
            }
        }
    }

    public RefreshStepFailures Take(int ruvId)
    {
        lock (_lock)
        {
            return _watched.Remove(ruvId, out RefreshStepFailures failures) ? failures : RefreshStepFailures.None;
        }
    }
}
