using Ruvarr.Contracts;

namespace Ruvarr.Abstractions;

public abstract class QueueNotifier<TItem> where TItem : notnull, IQueueItemSummary
{
    private readonly record struct QueueEntry(TItem Item, LinkedListNode<int> Node, bool RefreshAgain, bool IsPriority);

    private readonly Lock _lock = new();
    private readonly Dictionary<int, QueueEntry> _items = [];
    private readonly LinkedList<int> _order = new();
    private readonly HashSet<int> _read = [];

    public void Enqueue(int ruvId, string programName) => TryEnqueue(ruvId, programName);

    protected bool TryEnqueue(int ruvId, string programName)
    {
        lock (_lock)
        {
            if (_items.ContainsKey(ruvId))
            {
                return false;
            }

            LinkedListNode<int> node = _order.AddLast(ruvId);
            _items[ruvId] = new QueueEntry(CreatePending(ruvId, programName), node, false, false);
            return true;
        }
    }

    public void PriorityEnqueue(int ruvId, string programName)
    {
        lock (_lock)
        {
            if (_items.TryGetValue(ruvId, out QueueEntry entry))
            {
                if (entry.Item.IsProcessing)
                {
                    // Record a pending re-refresh; do not disturb the in-flight pass.
                    // The flag is a bool so N calls record exactly one follow-up.
                    _items[ruvId] = entry with { RefreshAgain = true };
                    return;
                }

                _order.Remove(entry.Node);
                LinkedListNode<int> node = _order.AddFirst(ruvId);
                _items[ruvId] = new QueueEntry(entry.Item, node, false, true);
                _read.Remove(ruvId);
                return;
            }

            LinkedListNode<int> newNode = _order.AddFirst(ruvId);
            _items[ruvId] = new QueueEntry(CreatePending(ruvId, programName), newNode, false, true);
        }
    }

    public void MarkProcessing(int ruvId)
    {
        lock (_lock)
        {
            if (_items.TryGetValue(ruvId, out QueueEntry entry))
            {
                _items[ruvId] = entry with { Item = WithProcessingStatus(entry.Item) };
            }
        }
    }

    public void MarkComplete(int ruvId)
    {
        lock (_lock)
        {
            if (_items.Remove(ruvId, out QueueEntry entry))
            {
                _order.Remove(entry.Node);

                if (entry.RefreshAgain)
                {
                    LinkedListNode<int> newNode = _order.AddFirst(ruvId);
                    _items[ruvId] = new QueueEntry(CreatePending(ruvId, entry.Item.ProgramName), newNode, false, true);
                    _read.Remove(ruvId);
                    return;
                }
            }

            _read.Remove(ruvId);
        }
    }

    public IReadOnlyList<TItem> Items
    {
        get
        {
            lock (_lock)
            {
                List<TItem> processing = [];
                List<TItem> pending = [];

                LinkedListNode<int>? current = _order.First;
                while (current is not null)
                {
                    if (_items.TryGetValue(current.Value, out QueueEntry entry))
                    {
                        if (entry.Item.IsProcessing)
                        {
                            processing.Add(entry.Item);
                        }
                        else
                        {
                            pending.Add(entry.Item);
                        }
                    }

                    current = current.Next;
                }

                processing.AddRange(pending);
                return processing;
            }
        }
    }

    protected abstract TItem CreatePending(int ruvId, string programName);

    protected abstract TItem WithProcessingStatus(TItem item);

    protected IQueueLease? TryLeaseNext(Action<int> markComplete)
    {
        ArgumentNullException.ThrowIfNull(markComplete);

        if (!TryReadNext(out int ruvId, out bool isPriority))
        {
            return null;
        }

        return new QueueLease(ruvId, isPriority, markComplete);
    }

    protected bool TryReadNext(out int ruvId) => TryReadNext(out ruvId, out _);

    private bool TryReadNext(out int ruvId, out bool isPriority)
    {
        lock (_lock)
        {
            LinkedListNode<int>? current = _order.First;
            while (current is not null)
            {
                if (_items.TryGetValue(current.Value, out QueueEntry entry) && _read.Add(current.Value))
                {
                    ruvId = current.Value;
                    isPriority = entry.IsPriority;
                    return true;
                }

                current = current.Next;
            }

            ruvId = default;
            isPriority = false;
            return false;
        }
    }

    private sealed class QueueLease(int ruvId, bool isPriority, Action<int> markComplete) : IQueueLease
    {
        private bool _disposed;

        public int RuvId { get; } = ruvId;

        public bool IsPriority { get; } = isPriority;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            markComplete(RuvId);
        }
    }
}
