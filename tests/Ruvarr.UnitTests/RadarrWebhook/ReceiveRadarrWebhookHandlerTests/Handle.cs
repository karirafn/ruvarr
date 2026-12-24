using Microsoft.EntityFrameworkCore;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.RadarrWebhook.Commands.ReceiveRadarrWebhook;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrWebhook.ReceiveRadarrWebhookHandlerTests;

public sealed class Handle : IDisposable
{
    private const int TmdbId = 771;

    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly IRadarrMissingMoviesCache _missingMoviesCache = Substitute.For<IRadarrMissingMoviesCache>();
    private readonly RecordingMovieMissingHandler _movieMissingHandler = new();
    private readonly RecordingLogger<ReceiveRadarrWebhookHandler> _logger = new();
    private readonly ServiceProvider _serviceProvider;
    private readonly RuvarrDbContext _dbContext;

    public Handle()
    {
        _serviceProvider = new ServiceCollection()
            .AddSingleton<IDomainEventHandler<MovieMissingEvent>>(_movieMissingHandler)
            .BuildServiceProvider();
        DbContextOptions<RuvarrDbContext> options = new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _dbContext = new RuvarrDbContext(options, _serviceProvider);
        _settingsStore.Current.Returns(new RuvarrSettings(RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "key"));
        GivenRadarrHolds(new RadarrMovie(12, TmdbId, HasFile: true, Monitored: true, IsAvailable: true));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _serviceProvider.Dispose();
    }

    private ReceiveRadarrWebhookHandler CreateSut() =>
        new(_dbContext, _settingsStore, _radarr, _missingMoviesCache, _logger);

    private void GivenRadarrHolds(params RadarrMovie[] movies) =>
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(movies));

    private void GivenRadarrMissingList(params RadarrMovie[] movies) =>
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>(movies));

    private async Task SeedMovieAsync(RadarrMovieStatus status = RadarrMovieStatus.NotTracked)
    {
        TmdbMovie movie = new TmdbMovieBuilder().WithId(TmdbId).Build();
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(status));
        movie.ClearDomainEvents();
        _dbContext.Add(movie);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<RadarrMovieStatus> StoredStatusAsync()
    {
        _dbContext.ChangeTracker.Clear();
        TmdbMovie movie = await _dbContext.Set<TmdbMovie>().SingleAsync(m => m.TmdbId == TmdbId, TestContext.Current.CancellationToken);
        return movie.RadarrStatus;
    }

    private static ReceiveRadarrWebhookCommand Delivery(string? eventType, int? tmdbId = TmdbId) =>
        new(eventType, new RadarrWebhookMovie(tmdbId));

    [Theory]
    [InlineData("Download")]
    [InlineData("Rename")]
    [InlineData("MovieFileDelete")]
    [InlineData("MovieDelete")]
    public async Task RefreshesTheMovieStatusFromRadarr(string eventType)
    {
        // Arrange
        await SeedMovieAsync(RadarrMovieStatus.NotTracked);

        // Act
        RuvarrResult result = await CreateSut().Handle(Delivery(eventType), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.Downloaded);
    }

    [Fact]
    public async Task StoresThatRadarrNoLongerHoldsTheMovie_AfterMovieDelete()
    {
        // Arrange
        await SeedMovieAsync(RadarrMovieStatus.Downloaded);
        GivenRadarrHolds();

        // Act
        await CreateSut().Handle(Delivery("MovieDelete"), TestContext.Current.CancellationToken);

        // Assert
        _dbContext.ChangeTracker.Clear();
        TmdbMovie movie = await _dbContext.Set<TmdbMovie>().SingleAsync(m => m.TmdbId == TmdbId, TestContext.Current.CancellationToken);
        movie.IsInRadarr.ShouldBeFalse();
    }

    [Fact]
    public async Task ClearsTheMissingMoviesCacheBeforeReadingTheStatus()
    {
        // Arrange
        await SeedMovieAsync();
        GivenRadarrHolds(new RadarrMovie(12, TmdbId, HasFile: false, Monitored: true, IsAvailable: true));
        GivenRadarrMissingList();

        // Act
        await CreateSut().Handle(Delivery("MovieFileDelete"), TestContext.Current.CancellationToken);

        // Assert
        Received.InOrder(() =>
        {
            _missingMoviesCache.InvalidateMissingMovies();
            _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task RaisesMovieMissingEvent_WhenTheRefreshTurnsTheMovieMissing()
    {
        // Arrange
        await SeedMovieAsync(RadarrMovieStatus.Downloaded);
        RadarrMovie wanted = new(12, TmdbId, HasFile: false, Monitored: true, IsAvailable: true);
        GivenRadarrHolds(wanted);
        GivenRadarrMissingList(wanted);

        // Act
        await CreateSut().Handle(Delivery("MovieFileDelete"), TestContext.Current.CancellationToken);

        // Assert
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.Missing);
        _movieMissingHandler.Handled.ShouldHaveSingleItem().Movie.TmdbId.ShouldBe(TmdbId);
    }

    [Fact]
    public async Task KeepsTheStoredStatus_WhenTheRadarrReadFails()
    {
        // Arrange
        await SeedMovieAsync(RadarrMovieStatus.Missing);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(ApiClientErrors.RequestFailed));

        // Act
        RuvarrResult result = await CreateSut().Handle(Delivery("Download"), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.Missing);
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("Grab")]
    [InlineData("Health")]
    [InlineData("MovieAdded")]
    [InlineData(null)]
    public async Task DoesNothing_ForOtherEventTypes(string? eventType)
    {
        // Arrange
        await SeedMovieAsync();

        // Act
        RuvarrResult result = await CreateSut().Handle(Delivery(eventType), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _radarr.ReceivedCalls().ShouldBeEmpty();
        _missingMoviesCache.DidNotReceive().InvalidateMissingMovies();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Fact]
    public async Task DoesNothing_WhenTheMovieIsUnknown()
    {
        // Arrange
        await SeedMovieAsync();

        // Act
        RuvarrResult result = await CreateSut().Handle(Delivery("Download", TmdbId + 1), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _radarr.ReceivedCalls().ShouldBeEmpty();
        _missingMoviesCache.DidNotReceive().InvalidateMissingMovies();
    }

    [Fact]
    public async Task DoesNothing_WhenThePayloadHasNoMovie()
    {
        // Act
        RuvarrResult result = await CreateSut().Handle(new ReceiveRadarrWebhookCommand("Download", null), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _radarr.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task DoesNothing_WhenRadarrIsNotConfigured()
    {
        // Arrange
        await SeedMovieAsync();
        _settingsStore.Current.Returns(RuvarrSettings.Empty);

        // Act
        RuvarrResult result = await CreateSut().Handle(Delivery("Download"), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _radarr.ReceivedCalls().ShouldBeEmpty();
        _missingMoviesCache.DidNotReceive().InvalidateMissingMovies();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.NotTracked);
    }

    private sealed class RecordingMovieMissingHandler : IDomainEventHandler<MovieMissingEvent>
    {
        public List<MovieMissingEvent> Handled { get; } = [];

        public Task Handle(MovieMissingEvent @event, CancellationToken cancellationToken)
        {
            Handled.Add(@event);
            return Task.CompletedTask;
        }
    }
}