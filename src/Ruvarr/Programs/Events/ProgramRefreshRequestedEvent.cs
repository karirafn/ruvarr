using Ruvarr.Abstractions;

namespace Ruvarr.Programs.Events;

// UserRequested marks a refresh the user asked for, which shows a refresh toast; a job's refresh shows none.
internal sealed record ProgramRefreshRequestedEvent(
    int RuvId,
    string Name,
    bool HasSeries,
    bool HasMultipleEpisodes,
    bool UserRequested = false,
    bool IsLeftUnmatched = false) : IDomainEvent;
