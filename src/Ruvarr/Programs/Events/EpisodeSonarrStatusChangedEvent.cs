using Ruvarr.Abstractions;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Events;

internal sealed record EpisodeSonarrStatusChangedEvent(RuvEpisode Episode) : IDomainEvent;
