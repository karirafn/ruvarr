using Ruvarr.Abstractions;

namespace Ruvarr.Programs.Events;

internal sealed record ProgramUnmatchedEvent(int RuvId, string Name) : IDomainEvent;
