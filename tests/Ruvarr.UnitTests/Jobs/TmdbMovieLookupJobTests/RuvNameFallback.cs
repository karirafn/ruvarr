using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Quartz;

using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.UnitTests.Jobs.TmdbMovieLookupJobTests;

public sealed class RuvNameFallback : IDisposable
{
    private const string Name = "Bíódagar";
    private const string Strand = "Íslenskt bíóhaust";
    private static readonly DateTime Released = new(1994, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public RuvNameFallback()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settingsStore.Current.Returns(new RuvarrSettings(TmdbApiKey: "tmdb-key"));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    private async Task AddCandidateAsync(string? foreignName)
    {
        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(1)
            .WithName(Name)
            .WithForeignName(foreignName)
            .WithMovieCandidate()
            .Build();
        program.TryAddEpisode("ep", new Uri("https://example.test/ep"), Name, "Description", new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(82));
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private void Search(string text, params SearchMovie[] results) =>
        _tmdb.SearchMovieAsync(text, Arg.Any<CancellationToken>())
            .Returns(new SearchContainer<SearchMovie> { Results = [.. results] });

    private void Details(int id, int? runtime = 82, string? icelandicName = null) =>
        _tmdb.GetMovieAsync(id, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .Returns(new Movie
            {
                Id = id,
                Title = "Days of Cinema",
                Runtime = runtime,
                ReleaseDate = Released,
                Translations = icelandicName is null
                    ? null
                    : new TranslationsContainer
                    {
                        Translations = [new Translation { Iso_639_1 = "is", Data = new TranslationData { Name = icelandicName } }],
                    },
            });

    private static SearchMovie Hit(int id, string title, string originalTitle, string language) =>
        new() { Id = id, Title = title, OriginalTitle = originalTitle, OriginalLanguage = language };

    private async Task<RuvProgram> RunAsync()
    {
        TmdbMovieLookupJob job = new(
            NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());
        await job.Execute(_context, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<RuvProgram>().Include(x => x.Movie).SingleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MatchesTheRuvName_WhenTheForeignNameFindsNothing_AndTheResultIsIcelandic()
    {
        await AddCandidateAsync(Strand);
        Search(Strand);
        Search(Name, Hit(72596, "Movie Days", Name, "is"));
        Details(72596);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(72596);
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenTheSingleNameResultOnlyHasAnEqualTitle()
    {
        await AddCandidateAsync(Strand);
        Search(Strand);
        Search(Name, Hit(1, Name, "Days", "en"));
        Details(1);

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenTheSingleNameResultHasAnEqualOriginalTitleInAnotherLanguage()
    {
        await AddCandidateAsync(Strand);
        Search(Strand);
        Search(Name, Hit(2, "Days", Name, "en"));
        Details(2);

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task MatchesTheSingleNameResult_WhoseIcelandicTranslationEqualsTheName()
    {
        await AddCandidateAsync(Strand);
        Search(Strand);
        Search(Name, Hit(5, "Other", "Other", "en"));
        Details(5, icelandicName: Name);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(5);
    }

    [Fact]
    public async Task DoesNotSearchTheRuvName_WhenTheForeignNameMatches()
    {
        await AddCandidateAsync("Movie Days");
        Search("Movie Days", Hit(7, "Movie Days", "Movie Days", "en"));
        Details(7);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(7);
        await _tmdb.DidNotReceive().SearchMovieAsync(Name, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reschedules_AndDoesNotSearchTheRuvName_WhenADetailsCallFailsForTheForeignName()
    {
        await AddCandidateAsync("Movie Days");
        Search("Movie Days", Hit(7, "Movie Days", "Movie Days", "en"));
        _tmdb.GetMovieAsync(7, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("down"));

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
        await _tmdb.DidNotReceive().SearchMovieAsync(Name, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenTheNameResultIsOutsideTheRuntimeWindow()
    {
        await AddCandidateAsync(Strand);
        Search(Strand);
        Search(Name, Hit(72596, Name, Name, "is"));
        Details(72596, runtime: 120);

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task SearchesTheRuvNameWithoutTheIcelandicRequirement_WhenThereIsNoForeignName()
    {
        await AddCandidateAsync(null);
        Search(Name, Hit(9, Name, Name, "en"));
        Details(9);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(9);
        await _tmdb.Received(1).SearchMovieAsync(Name, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesOnce_WhenTheForeignNameEqualsTheRuvName()
    {
        await AddCandidateAsync(Name);
        Search(Name);

        await RunAsync();

        await _tmdb.Received(1).SearchMovieAsync(Name, Arg.Any<CancellationToken>());
    }
}
