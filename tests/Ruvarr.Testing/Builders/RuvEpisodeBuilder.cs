using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Testing.Builders;

internal sealed class RuvEpisodeBuilder
{
    private RuvProgram _program = new RuvProgramBuilder().Build();
    private string _ruvId = Guid.NewGuid().ToString()[..6];
    private Uri _uri = new("http://test.com");
    private string _title = "Test Episode";
    private string _description = "Description";
    private DateTime _firstRun = DateTime.UtcNow;
    private TimeSpan _duration = TimeSpan.FromMinutes(30);
    private DateOnly? _expiryDate;
    private Uri? _subtitlesUri;

    public RuvEpisodeBuilder WithProgram(RuvProgram program)
    {
        _program = program;
        return this;
    }

    public RuvEpisodeBuilder WithRuvId(string ruvId)
    {
        _ruvId = ruvId;
        return this;
    }

    public RuvEpisodeBuilder WithUri(Uri uri)
    {
        _uri = uri;
        return this;
    }

    public RuvEpisodeBuilder WithTitle(string title)
    {
        _title = title;
        return this;
    }

    public RuvEpisodeBuilder WithDescription(string description)
    {
        _description = description;
        return this;
    }

    public RuvEpisodeBuilder WithFirstRun(DateTime firstRun)
    {
        _firstRun = firstRun;
        return this;
    }

    public RuvEpisodeBuilder WithDuration(TimeSpan duration)
    {
        _duration = duration;
        return this;
    }

    public RuvEpisodeBuilder WithExpiryDate(DateOnly? expiryDate)
    {
        _expiryDate = expiryDate;
        return this;
    }

    public RuvEpisodeBuilder WithSubtitlesUri(Uri? subtitlesUri)
    {
        _subtitlesUri = subtitlesUri;
        return this;
    }

    public RuvEpisode Build() => RuvEpisode.Create(
        program: _program,
        id: _ruvId,
        uri: _uri,
        title: _title,
        description: _description,
        firstRun: _firstRun,
        duration: _duration,
        expiryDate: _expiryDate,
        subtitlesUri: _subtitlesUri);

    public RuvEpisode BuildWithScheduledLookup()
    {
        RuvEpisode episode = Build();
        episode.ScheduleLookup();
        return episode;
    }

    public RuvEpisode BuildMatched(int tvdbId = 1, int season = 1, int episodeNumber = 1)
    {
        RuvEpisode episode = Build();
        episode.Match(tvdbId: tvdbId, season: season, episode: episodeNumber, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        return episode;
    }

    public RuvEpisode BuildMatchedWithStatus(SonarrEpisodeStatus status, int tvdbId = 1)
    {
        RuvEpisode episode = Build();
        episode.Match(tvdbId: tvdbId, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.Of(tvdbId, status), origin: MatchOrigin.Automatic);
        return episode;
    }

    public RuvEpisode BuildMovieWithRadarrStatus(RadarrMovieStatus status)
    {
        TmdbMovie movie = new TmdbMovieBuilder().Build();
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(status));
        movie.ClearDomainEvents();
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.MatchTmdb(movie);
        program.ClearDomainEvents();
        _program = program;
        return Build();
    }
}
