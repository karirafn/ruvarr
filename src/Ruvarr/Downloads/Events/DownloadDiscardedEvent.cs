using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;

namespace Ruvarr.Downloads.Events;

internal sealed record DownloadDiscardedEvent(DownloadQueueItem Item) : IDomainEvent;
