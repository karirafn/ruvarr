using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbSeriesLookup.Jobs;
using Ruvarr.TvdbSeriesLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TvdbSeriesLookupJobTests;

public sealed class EpisodeLinkRemoval : IDisposable
{
    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly TvdbSeriesLookupNotifier _lookupQueue = new();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");

    public EpisodeLinkRemoval()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            TvdbApiKey: "tvdb-key", TmdbApiKey: "tmdb-key"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_dbPath);
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .UseSnakeCaseNamingConvention()
            .Options,
        _serviceProvider);

    [Fact]
    public async Task RemovesLinksOfAProgramWithoutSeriesWhenItIsMatchedToASeries()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using (RuvarrDbContext seed = CreateDbContext())
        {
            await seed.Database.EnsureCreatedAsync(cancellationToken);
            RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithName("Katla").WithMultipleEpisodes().Build();
            program.TryAddEpisode("ep-1", new Uri("http://ruv.is/1"), "One", "d", DateTime.UtcNow, TimeSpan.FromMinutes(30));
            program.Episodes.Single().Match(11, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Manual);
            seed.Set<RuvProgram>().Add(program);
            await seed.SaveChangesAsync(cancellationToken);
        }

        Datum match = new DatumBuilder().WithName("Katla").WithTvdbId("100").Build();
        _tvdb.SearchAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new SearchResponse(
                Status: "success",
                Data: [match],
                Links: new Links(Prev: null, Self: new Uri("http://test.com"), Next: null, TotalItems: 1, PageSize: 1)));
        _lookupQueue.Enqueue(1, "Katla");

        // Act
        using (RuvarrDbContext act = CreateDbContext())
        {
            TvdbSeriesLookupJob sut = new(
                NullLogger<TvdbSeriesLookupJob>.Instance, act, _tvdb, _lookupQueue,
                new DomainEventBroadcaster(), _settingsStore, new ProgramRefreshFailures());
            await sut.Execute(_context, cancellationToken);
        }

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext();
        (await assertContext.Set<RuvProgram>().SingleAsync(cancellationToken)).Series.ShouldNotBeNull();
        (await assertContext.Set<TvdbEpisode>().CountAsync(cancellationToken)).ShouldBe(0);
    }
}
