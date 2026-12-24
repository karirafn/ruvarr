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

public sealed class RuntimeMatching : IDisposable
{
    private const string Title = "The Jungle Book";

    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public RuntimeMatching()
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

    private TmdbMovieLookupJob CreateJob() => new(
        NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());

    private Task<RuvProgram> AddCandidateAsync(params (DateTime FirstRun, int Minutes)[] episodes) =>
        AddCandidateAsync(Title, episodes);

    private async Task<RuvProgram> AddCandidateAsync(string foreignName, params (DateTime FirstRun, int Minutes)[] episodes)
    {
        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(37530)
            .WithName("Skógarlíf")
            .WithForeignName(foreignName)
            .WithMovieCandidate()
            .Build();

        foreach ((DateTime firstRun, int minutes) in episodes)
        {
            program.TryAddEpisode(
                $"ep-{minutes}-{firstRun.Ticks}",
                new Uri("https://example.test/ep"),
                "Skógarlíf",
                "Description",
                firstRun,
                TimeSpan.FromMinutes(minutes));
        }

        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return program;
    }

    private async Task<RuvProgram> AddCandidateAsync(int minutes) =>
        await AddCandidateAsync((new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), minutes));

    private void SearchReturns(params SearchMovie[] results) =>
        _tmdb.SearchMovieAsync(Title, Arg.Any<CancellationToken>())
            .Returns(new SearchContainer<SearchMovie> { Results = [.. results] });

    private void DetailsReturn(int id, int? runtime, DateTime? releaseDate, string title = Title) =>
        _tmdb.GetMovieAsync(id, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .Returns(new Movie { Id = id, Title = title, Runtime = runtime, ReleaseDate = releaseDate });

    private static SearchMovie Result(int id, string title = Title) =>
        new() { Id = id, Title = title, OriginalTitle = title };

    private void JungleBooks(params int[] ids)
    {
        SearchReturns([.. ids.Select(id => Result(id))]);
        DetailsReturn(9325, 78, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));
        DetailsReturn(278927, 106, new DateTime(2016, 4, 7, 0, 0, 0, DateTimeKind.Utc));
        DetailsReturn(10144, 111, new DateTime(1994, 12, 23, 0, 0, 0, DateTimeKind.Utc));
    }

    private async Task<RuvProgram> ReloadAsync(int ruvId)
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<RuvProgram>()
            .Include(x => x.Movie)
            .SingleAsync(x => x.RuvId == ruvId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MatchesTheOneSameTitleResultWithinTenPercentOfTheRuvRuntime()
    {
        // Arrange
        await AddCandidateAsync(75);
        JungleBooks(9325, 278927, 10144);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldNotBeNull();
        program.Movie.TmdbId.ShouldBe(9325);
    }

    [Fact]
    public async Task StoresTheReleaseYearOfTheMatchedMovie()
    {
        // Arrange
        await AddCandidateAsync(75);
        JungleBooks(9325, 278927, 10144);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie!.Year.ShouldBe(1967);
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenNoSameTitleResultIsWithinTheWindow()
    {
        // Arrange
        await AddCandidateAsync(75);
        JungleBooks(278927, 10144);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldBeNull();
        program.LookupCount.ShouldBe(1);
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenSeveralSameTitleResultsAreWithinTheWindow()
    {
        // Arrange
        await AddCandidateAsync(108);
        JungleBooks(9325, 278927, 10144);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldBeNull();
        program.LookupCount.ShouldBe(1);
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenTheOnlyResultWithinTheWindowHasNoReleaseDate()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(Result(9325));
        DetailsReturn(9325, 78, releaseDate: null);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenADetailsCallFails()
    {
        // Arrange
        await AddCandidateAsync(75);
        JungleBooks(9325, 278927);
        _tmdb.GetMovieAsync(278927, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("TMDB unreachable"));

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task IgnoresResultsWhoseTitleDiffers()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(Result(9325, "The Jungle Book 2"));
        DetailsReturn(9325, 75, new DateTime(2003, 2, 7, 0, 0, 0, DateTimeKind.Utc), "The Jungle Book 2");

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldBeNull();
    }

    [Fact]
    public async Task UsesTheRuntimeOfTheEpisodeWithTheNewestFirstRun()
    {
        // Arrange
        await AddCandidateAsync(
            (new DateTime(2024, 12, 20, 20, 0, 0, DateTimeKind.Utc), 108),
            (new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), 75));
        JungleBooks(9325, 278927, 10144);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie!.TmdbId.ShouldBe(9325);
    }

    [Fact]
    public async Task MatchesByIcelandicTranslation_WithinTheWindow()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(Result(9325, "Something Else"));
        _tmdb.GetMovieAsync(9325, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .Returns(new Movie
            {
                Id = 9325,
                Title = "Something Else",
                Runtime = 78,
                ReleaseDate = new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc),
                Translations = new TranslationsContainer
                {
                    Translations = [new Translation { Iso_639_1 = "is", Data = new TranslationData { Name = Title } }],
                },
            });

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie!.TmdbId.ShouldBe(9325);
    }

    [Theory]
    [InlineData("the jungle book")]
    [InlineData("THE JUNGLE BOOK.")]
    [InlineData("The  Jungle-Book")]
    public async Task MatchesATitleThatDiffersOnlyInCaseOrPunctuation(string resultTitle)
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(Result(9325, resultTitle));
        DetailsReturn(9325, 78, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc), resultTitle);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie!.TmdbId.ShouldBe(9325);
    }

    [Fact]
    public async Task MatchesAnOriginalTitleThatDiffersOnlyInCaseOrPunctuation()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(new SearchMovie { Id = 9325, Title = "Skógarlíf", OriginalTitle = "the jungle book!" });
        DetailsReturn(9325, 78, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie!.TmdbId.ShouldBe(9325);
    }

    [Theory]
    [InlineData("L\u2019apparition", "L'Apparition")]
    [InlineData("Mr. Bates", "Mr Bates")]
    [InlineData("En Corps", "En corps")]
    public async Task MatchesAnOriginalTitleThatDiffersFromTheForeignNameOnlyInCaseOrPunctuation(
        string foreignName, string originalTitle)
    {
        // Arrange
        await AddCandidateAsync(foreignName, (new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), 75));
        _tmdb.SearchMovieAsync(foreignName, Arg.Any<CancellationToken>())
            .Returns(new SearchContainer<SearchMovie>
            {
                Results = [new SearchMovie { Id = 9325, Title = "Something Else", OriginalTitle = originalTitle }],
            });
        DetailsReturn(9325, 78, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc), originalTitle);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie!.TmdbId.ShouldBe(9325);
    }

    [Fact]
    public async Task DoesNotMatch_AndReschedules_WhenTheTitleHasAnExtraNumber()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(Result(9325, "The Jungle Book 2"));
        DetailsReturn(9325, 78, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc), "The Jungle Book 2");

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram program = await ReloadAsync(37530);
        program.Movie.ShouldBeNull();
        program.NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task DoesNotMatch_WhenTitleAndOriginalTitleAreNull()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchMovie secondResultSoTheTranslationPathIsSkipped = Result(1, "Something Else");
        SearchReturns(new SearchMovie { Id = 9325, Title = null!, OriginalTitle = null! }, secondResultSoTheTranslationPathIsSkipped);
        DetailsReturn(9325, 78, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        (await ReloadAsync(37530)).Movie.ShouldBeNull();
    }

    [Fact]
    public async Task MatchesByIcelandicTranslation_ThatDiffersOnlyInCaseOrPunctuation()
    {
        // Arrange
        await AddCandidateAsync(75);
        SearchReturns(Result(9325, "Something Else"));
        _tmdb.GetMovieAsync(9325, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .Returns(new Movie
            {
                Id = 9325,
                Title = "Something Else",
                Runtime = 78,
                ReleaseDate = new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc),
                Translations = new TranslationsContainer
                {
                    Translations = [new Translation { Iso_639_1 = "is", Data = new TranslationData { Name = "the jungle book." } }],
                },
            });

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        (await ReloadAsync(37530)).Movie!.TmdbId.ShouldBe(9325);
    }

    [Fact]
    public async Task ReusesAnExistingMovieRowWithTheSameTmdbId()
    {
        // Arrange
        RuvProgram earlierBroadcast = new RuvProgramBuilder().WithRuvId(1).Build();
        earlierBroadcast.MatchTmdb(new TmdbMovieBuilder().WithId(9325).WithName("The Jungle Book").WithYear(1967).Build());
        _dbContext.Add(earlierBroadcast);
        await AddCandidateAsync(75);
        JungleBooks(9325, 278927, 10144);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        _dbContext.ChangeTracker.Clear();
        (await _dbContext.Set<TmdbMovie>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        (await ReloadAsync(37530)).Movie!.TmdbId.ShouldBe(9325);
    }
}