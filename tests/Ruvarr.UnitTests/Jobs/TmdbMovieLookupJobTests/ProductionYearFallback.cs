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

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.UnitTests.Jobs.TmdbMovieLookupJobTests;

public sealed class ProductionYearFallback : IDisposable
{
    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public ProductionYearFallback()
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

    private async Task AddCandidateAsync(string name, string? foreignName, string? description, double minutes)
    {
        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(1)
            .WithName(name)
            .WithForeignName(foreignName)
            .WithDescription(description)
            .WithMovieCandidate()
            .Build();
        program.TryAddEpisode("ep", new Uri("https://example.test/ep"), name, "Description", new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(minutes));
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private void Search(string text, params SearchMovie[] results) =>
        _tmdb.SearchMovieAsync(text, Arg.Any<CancellationToken>())
            .Returns(new SearchContainer<SearchMovie> { Results = [.. results] });

    private void Details(int id, string title, int year, int? runtime, string? originalTitle = null, string? icelandicName = null) =>
        _tmdb.GetMovieAsync(id, MovieMethods.Translations, Arg.Any<CancellationToken>())
            .Returns(new Movie
            {
                Id = id,
                Title = title,
                OriginalTitle = originalTitle,
                Runtime = runtime,
                ReleaseDate = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Translations = icelandicName is null
                    ? null
                    : new TranslationsContainer
                    {
                        Translations = [new Translation { Iso_639_1 = "is", Data = new TranslationData { Name = icelandicName } }],
                    },
            });

    private static SearchMovie Hit(int id, string title) => new() { Id = id, Title = title, OriginalTitle = title };

    private async Task<RuvProgram> RunAsync()
    {
        TmdbMovieLookupJob job = new(
            NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());
        await job.Execute(_context, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<RuvProgram>().Include(x => x.Movie).SingleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PicksTheFilmOfTheProductionYear_AmongRemakes()
    {
        await AddCandidateAsync("Kraftaverk á 34. stræti", "Miracle on 34th Street", "Mynd frá 1994.", 109);
        Search("Miracle on 34th Street", Hit(1, "Miracle on 34th Street"), Hit(2, "Miracle on 34th Street"), Hit(3, "Miracle on 34th Street"));
        Search("Kraftaverk á 34. stræti");
        Details(1, "Miracle on 34th Street", 1994, 114);
        Details(2, "Miracle on 34th Street", 1973, 100);
        Details(3, "Miracle on 34th Street", 1947, 96);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(1);
    }

    [Fact]
    public async Task MatchesWithoutTheLeadingArticle_WhenOnlyThatQueryFindsTheFilm()
    {
        await AddCandidateAsync("Hljóð frelsisins", "The Sound of Freedom", "Bandarísk mynd frá árinu 2023.", 126);
        Search("The Sound of Freedom");
        Search("Hljóð frelsisins");
        Search("Sound of Freedom", Hit(5, "Sound of Freedom"));
        Details(5, "Sound of Freedom", 2023, 131);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(5);
    }

    [Fact]
    public async Task MatchesAFilmWhoseTitleHasAnArticleTheForeignNameLacks()
    {
        await AddCandidateAsync("Skrattan klæðist Prada", "Devil Wears Prada", "frá 2006", 109);
        Search("Devil Wears Prada");
        Search("Skrattan klæðist Prada", Hit(6, "The Devil Wears Prada"));
        Details(6, "The Devil Wears Prada", 2006, 109);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(6);
    }

    [Fact]
    public async Task MatchesDespiteAccentsAndApostrophes()
    {
        await AddCandidateAsync("Ómælið", "L’immensitá", "frá 2022", 97);
        Search("L’immensitá", Hit(7, "L'immensità"));
        Search("Ómælið");
        Details(7, "L'immensità", 2022, 97);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(7);
    }

    [Fact]
    public async Task MatchesTheRuvNameWithoutAccents_AndRejectsTheRemake()
    {
        await AddCandidateAsync("Dúmbó", null, "Teiknimynd frá 1941", 62);
        Search("Dúmbó", Hit(8, "Dumbo"), Hit(9, "Dumbo"));
        Details(8, "Dumbo", 1941, 64);
        Details(9, "Dumbo", 2019, 112);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(8);
    }

    [Fact]
    public async Task MatchesAnOriginalTitleEqualToTheRuvName()
    {
        await AddCandidateAsync("Óráð", null, "frá 2023", 85);
        Search("Óráð", Hit(10, "Delirium"));
        Details(10, "Delirium", 2023, 95, originalTitle: "Óráð");

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(10);
    }

    [Fact]
    public async Task MatchesAShortFilmWithinOneMinute()
    {
        await AddCandidateAsync("Ómur jóla", null, "frá 2024", 2.3);
        Search("Ómur jóla", Hit(11, "Christmas Echo"));
        Details(11, "Christmas Echo", 2024, 3, icelandicName: "Ómur jóla");

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(11);
    }

    [Fact]
    public async Task QualifiesAResultWhoseOnlyEqualTitleIsTheIcelandicTranslation_AmongSeveral()
    {
        await AddCandidateAsync("Ómur jóla", null, "frá 2024", 90);
        Search("Ómur jóla", Hit(11, "Christmas Echo"), Hit(12, "Other"));
        Details(11, "Christmas Echo", 2024, 90, icelandicName: "Ómur jóla");
        Details(12, "Other", 2024, 90);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(11);
    }

    [Fact]
    public async Task DoesNotMatch_WhenTheReleaseYearIsOneOff()
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        Search("Dúmbó", Hit(8, "Dumbo"));
        Details(8, "Dumbo", 1942, 64);

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotMatch_WhenSeveralResultsQualify()
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        Search("Dúmbó", Hit(8, "Dumbo"), Hit(9, "Dumbo"));
        Details(8, "Dumbo", 1941, 64);
        Details(9, "Dumbo", 1941, 63);

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotMatch_WhenADetailsRequestFails_EvenIfAnotherResultQualifies(bool apiException)
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        Search("Dúmbó", Hit(8, "Dumbo"), Hit(9, "Dumbo"));
        Details(8, "Dumbo", 1941, 64);
        Exception failure = apiException ? new TMDbServerException(new TMDbStatusMessage()) : new HttpRequestException();
        _tmdb.GetMovieAsync(9, MovieMethods.Translations, Arg.Any<CancellationToken>()).ThrowsAsync(failure);

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotSearchAgain_WhenTheDescriptionStatesNoYear()
    {
        await AddCandidateAsync("Dúmbó", null, null, 62);
        Search("Dúmbó");

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
        await _tmdb.Received(1).SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MakesNoExtraRequest_WhenTheCurrentRulesMatch()
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        Search("Dúmbó", Hit(8, "Dúmbó"));
        _tmdb.GetMovieAsync(8, MovieMethods.Undefined, Arg.Any<CancellationToken>())
            .Returns(new Movie { Id = 8, Title = "Dúmbó", Runtime = 62, ReleaseDate = new DateTime(1950, 1, 1, 0, 0, 0, DateTimeKind.Utc) });

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(8);
        await _tmdb.Received(1).SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _tmdb.DidNotReceive().GetMovieAsync(Arg.Any<int>(), MovieMethods.Translations, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotRunTheFallback_WhenACurrentRuleSearchFails()
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        _tmdb.SearchMovieAsync("Dúmbó", Arg.Any<CancellationToken>()).Returns(new SearchContainer<SearchMovie> { Results = null! });

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        await _tmdb.Received(1).SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PostponesAndRethrows_WhenAFallbackSearchFails()
    {
        await AddCandidateAsync("Dúmbó", "Dumbo", "frá 1941", 62);
        Search("Dúmbó");
        int calls = 0;
        _tmdb.SearchMovieAsync("Dumbo", Arg.Any<CancellationToken>()).Returns(_ => ++calls == 1
            ? new SearchContainer<SearchMovie> { Results = [] }
            : throw new HttpRequestException());

        TmdbMovieLookupJob job = new(
            NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());

        await Should.ThrowAsync<HttpRequestException>(async () => await job.Execute(_context, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SearchesEachDistinctQueryOnce_AndRequestsDetailsOncePerPooledId()
    {
        await AddCandidateAsync("Konungur ljónanna", "The Lion King", "frá 1994", 88);
        Search("The Lion King", Hit(1, "The Lion King"));
        Search("Konungur ljónanna");
        Search("Lion King", Hit(1, "The Lion King"));
        Details(1, "The Lion King", 1994, 88);

        RuvProgram program = await RunAsync();

        program.Movie!.TmdbId.ShouldBe(1);
        // Today's rules search the foreign name and the RÚV name once each before the fallback runs.
        await _tmdb.Received(2).SearchMovieAsync("The Lion King", Arg.Any<CancellationToken>());
        await _tmdb.Received(2).SearchMovieAsync("Konungur ljónanna", Arg.Any<CancellationToken>());
        await _tmdb.Received(1).SearchMovieAsync("Lion King", Arg.Any<CancellationToken>());
        await _tmdb.Received(1).GetMovieAsync(1, MovieMethods.Translations, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotRunTheFallback_WhenACurrentRuleDetailsRequestFails()
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        Search("Dúmbó", Hit(8, "Dúmbó"));
        _tmdb.GetMovieAsync(8, MovieMethods.Undefined, Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());

        RuvProgram program = await RunAsync();

        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
        await _tmdb.Received(1).SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _tmdb.DidNotReceive().GetMovieAsync(Arg.Any<int>(), MovieMethods.Translations, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotRunTheFallback_WhenACurrentRuleSearchThrows()
    {
        await AddCandidateAsync("Dúmbó", null, "frá 1941", 62);
        _tmdb.SearchMovieAsync("Dúmbó", Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());
        TmdbMovieLookupJob job = new(
            NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());

        await Should.ThrowAsync<HttpRequestException>(async () => await job.Execute(_context, TestContext.Current.CancellationToken));

        await _tmdb.Received(1).SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _tmdb.DidNotReceive().GetMovieAsync(Arg.Any<int>(), Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>());
    }
}
