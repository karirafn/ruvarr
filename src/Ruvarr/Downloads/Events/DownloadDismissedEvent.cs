using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;

namespace Ruvarr.Downloads.Events;

// Kind is taken when the item is dismissed: events are dispatched after the save, and removing a program's movie match
// in the same save would otherwise turn a movie item's kind into Episode.
internal sealed record DownloadDismissedEvent(DownloadQueueItem Item, DownloadKind Kind) : IDomainEvent;
