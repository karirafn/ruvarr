using System.Net;

using Microsoft.EntityFrameworkCore;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Quartz;

using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.UnitTests.Jobs.TmdbMovieLookupJobTests;

public sealed class LookupFailure : IDisposable
{
    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RecordingLogger<TmdbMovieLookupJob> _logger = new();
    private readonly RuvarrDbContext _dbContext;

    public LookupFailure()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(TmdbApiKey: "tmdb-key"));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    public static TheoryData<Exception> PostponingExceptions() => new()
    {
        new TMDbServerException(new TMDbStatusMessage()),
        new TMDbServiceUnavailableException(new TMDbStatusMessage()),
        new GeneralHttpException(HttpStatusCode.BadGateway),
        new HttpRequestException("connection refused"),
    };

    private TmdbMovieLookupJob CreateJob() => new(
        _logger, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());

    private async Task AddCandidateAsync(int ruvId, string name)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithForeignName(null).WithMovieCandidate().Build();
        program.TryAddEpisode($"ep-{ruvId}", new Uri("https://example.test/ep"), name, "Description", new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(90));
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task AssertPostponedAsync(DateTime before, DateTime after, int lookupCount = 0)
    {
        _dbContext.ChangeTracker.Clear();
        RuvProgram stored = await _dbContext.Set<RuvProgram>().SingleAsync(TestContext.Current.CancellationToken);
        stored.LookupCount.ShouldBe(lookupCount);
        stored.NextLookup.ShouldNotBeNull();
        stored.NextLookup.Value.ShouldBeInRange(before.AddHours(1), after.AddHours(1));
    }

    [Theory]
    [MemberData(nameof(PostponingExceptions))]
    public async Task PostponesTheProgramAndRethrowsWhenTheSearchFails(Exception failure)
    {
        // Arrange
        await AddCandidateAsync(1, "Skógarlíf");
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(failure);

        // Act
        DateTime before = DateTime.UtcNow;
        Exception thrown = await Should.ThrowAsync<Exception>(
            async () => await CreateJob().Execute(_context, TestContext.Current.CancellationToken));
        DateTime after = DateTime.UtcNow;

        // Assert
        thrown.ShouldBeSameAs(failure);
        await AssertPostponedAsync(before, after);
    }

    [Fact]
    public async Task PostponesTheProgramWhenTheSearchTimesOut()
    {
        // Arrange
        await AddCandidateAsync(1, "Skógarlíf");
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TaskCanceledException());

        // Act
        DateTime before = DateTime.UtcNow;
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await CreateJob().Execute(_context, TestContext.Current.CancellationToken));
        DateTime after = DateTime.UtcNow;

        // Assert
        await AssertPostponedAsync(before, after);
    }

    [Fact]
    public async Task LogsAWarningNamingTheProgramWhenTheSearchTimesOut()
    {
        // Arrange
        await AddCandidateAsync(1, "Skógarlíf");
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TaskCanceledException());

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await CreateJob().Execute(_context, TestContext.Current.CancellationToken));

        // Assert
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("Skógarlíf", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LeavesTheProgramUnchangedWhenTheJobIsCancelled()
    {
        // Arrange
        await AddCandidateAsync(1, "Skógarlíf");
        using CancellationTokenSource cts = new();
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => CancelThenFailAsync());

        async Task<SearchContainer<SearchMovie>?> CancelThenFailAsync()
        {
            await cts.CancelAsync();
            throw new TaskCanceledException();
        }

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await CreateJob().Execute(_context, cts.Token));

        // Assert
        RuvProgram tracked = _dbContext.ChangeTracker.Entries<RuvProgram>().Single().Entity;
        tracked.NextLookup.ShouldBeNull();
        _dbContext.ChangeTracker.Clear();
        RuvProgram stored = await _dbContext.Set<RuvProgram>().SingleAsync(TestContext.Current.CancellationToken);
        stored.LookupCount.ShouldBe(0);
        stored.NextLookup.ShouldBeNull();
    }

    [Fact]
    public async Task LooksUpTheSecondProgramOnTheNextRun()
    {
        // Arrange
        await AddCandidateAsync(1, "Fyrsta");
        await AddCandidateAsync(2, "Önnur");
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromException<SearchContainer<SearchMovie>?>(new HttpRequestException("down")),
            Task.FromResult<SearchContainer<SearchMovie>?>(new SearchContainer<SearchMovie> { Results = [] }));

        // Act
        await Should.ThrowAsync<HttpRequestException>(
            async () => await CreateJob().Execute(_context, TestContext.Current.CancellationToken));
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        List<string> searched = [.. _tmdb.ReceivedCalls().Select(x => (string)x.GetArguments()[0]!)];
        searched.Count.ShouldBe(2);
        searched.Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task PostponesTheProgramWhenTheTranslationsRequestFails()
    {
        // Arrange
        await AddCandidateAsync(1, "Skógarlíf");
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new SearchContainer<SearchMovie>
        {
            Results = [new SearchMovie { Id = 5, Title = "Other", OriginalTitle = "Other", MediaType = MediaType.Movie }],
        });
        _tmdb.GetMovieAsync(5, MovieMethods.Translations, Arg.Any<CancellationToken>()).ThrowsAsync(new TMDbServerException(new TMDbStatusMessage()));

        // Act
        DateTime before = DateTime.UtcNow;
        await Should.ThrowAsync<TMDbServerException>(
            async () => await CreateJob().Execute(_context, TestContext.Current.CancellationToken));
        DateTime after = DateTime.UtcNow;

        // Assert
        await AssertPostponedAsync(before, after);
    }

    [Fact]
    public async Task LeavesTheProgramUnchangedWhenTheApiKeyIsRejected()
    {
        // Arrange
        await AddCandidateAsync(1, "Skógarlíf");
        _tmdb.SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TMDbAuthenticationException(new TMDbStatusMessage()));

        // Act
        await Should.ThrowAsync<TMDbAuthenticationException>(
            async () => await CreateJob().Execute(_context, TestContext.Current.CancellationToken));

        // Assert
        _dbContext.ChangeTracker.Clear();
        RuvProgram stored = await _dbContext.Set<RuvProgram>().SingleAsync(TestContext.Current.CancellationToken);
        stored.LookupCount.ShouldBe(0);
        stored.NextLookup.ShouldBeNull();
    }
}
