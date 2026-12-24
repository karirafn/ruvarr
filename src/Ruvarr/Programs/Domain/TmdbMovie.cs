using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Events;

namespace Ruvarr.Programs.Domain;

internal sealed class TmdbMovie
{
    private readonly List<RuvProgram> _programs = [];
    private readonly List<IDomainEvent> _domainEvents = [];

    private TmdbMovie()
    {
    }

    public required int TmdbId { get; init; }

    public required string Name { get; init; }

    public required int Year { get; init; }

    public RadarrMovieStatus RadarrStatus { get; private set; } = RadarrMovieStatus.NotTracked;

    public bool IsInRadarr { get; private set; }

    public IReadOnlyList<RuvProgram> Programs => _programs.AsReadOnly();

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public void ClearDomainEvents() => _domainEvents.Clear();

    // The oldest surviving motion picture dates from 1874; an earlier year is a data error.
    private const int MinYear = 1874;
    private const int MaxYear = 9999;

    public static TmdbMovie Create(int id, string name, int year)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(id, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(year, MinYear);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, MaxYear);

        return new()
        {
            TmdbId = id,
            Name = name,
            Year = year
        };
    }

    // The event is raised on the movie, not on a RÚV episode or program, so programs that share one
    // movie queue one download between them (ADR 0019).
    public void UpdateRadarrStatus(RadarrMovieLookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        RadarrMovieStatus previous = RadarrStatus;
        RadarrMovieStatus status = lookup.Status;
        RadarrStatus = status;
        IsInRadarr = lookup.IsInRadarr;

        if (previous != status)
        {
            _domainEvents.Add(new MovieRadarrStatusChangedEvent(this));
        }

        if (previous != RadarrMovieStatus.Missing && status == RadarrMovieStatus.Missing)
        {
            _domainEvents.Add(new MovieMissingEvent(this));
        }
    }
}