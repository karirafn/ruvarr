using Ruvarr.Abstractions;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Events;

internal sealed record EpisodeUnmatchedEvent(RuvEpisode Episode) : IDomainEvent;
