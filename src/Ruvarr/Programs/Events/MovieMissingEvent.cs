using Ruvarr.Abstractions;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Events;

internal sealed record MovieMissingEvent(TmdbMovie Movie) : IDomainEvent;