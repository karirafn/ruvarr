using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Jobs;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class MissingEpisodesSync
{
    private const int RuvProgramId = 301;
    private const int TvdbSeriesId = 9001;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public MissingEpisodesSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>()).Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes([new RuvTvEpisodeBuilder().WithId("301-1").WithTitle("Fyrsti þáttur").Build()])
            .Build());
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private async Task SeedMatchedProgramAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName("Ráðherrann").WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private static Season SeasonOf(int number, int fileCount, int episodeCount) =>
        new(number, true, new Statistics(fileCount, episodeCount, episodeCount, 0, [], 0));

    private async Task<bool> HasMissingEpisodesAfterSyncAsync(Season[] seasons, CancellationToken cancellationToken)
    {
        await SeedMatchedProgramAsync(cancellationToken);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>([SonarrSeriesBuilder.Build(1, TvdbSeriesId, seasons: seasons)]));
        _syncQueue.Enqueue(RuvProgramId, "Ráðherrann");
        using (RuvarrDbContext dbContext = CreateDbContext())
        {
            RuvEpisodesSyncJob sut = new(
                NullLogger<RuvEpisodesSyncJob>.Instance, _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());
            await sut.Execute(_context, cancellationToken);
        }

        using RuvarrDbContext assertContext = CreateDbContext();
        return (await assertContext.Set<RuvProgram>().SingleAsync(cancellationToken)).HasMissingEpisodes;
    }

    [Fact]
    public async Task FlagsMissingEpisodes_WhenASeasonHasOneFileOfTenEpisodes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (await HasMissingEpisodesAfterSyncAsync([SeasonOf(1, 1, 10)], ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task DoesNotFlagMissingEpisodes_WhenEverySeasonIsComplete()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (await HasMissingEpisodesAfterSyncAsync([SeasonOf(1, 10, 10), SeasonOf(2, 8, 8)], ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task DoesNotFlagMissingEpisodes_WhenASeasonHasNoEpisodesAndTheOthersAreComplete()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (await HasMissingEpisodesAfterSyncAsync([SeasonOf(1, 10, 10), SeasonOf(2, 0, 0)], ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task DoesNotFlagMissingEpisodes_WhenOnlySpecialsAreIncomplete()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (await HasMissingEpisodesAfterSyncAsync([SeasonOf(0, 1, 5), SeasonOf(1, 10, 10)], ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task DoesNotFlagMissingEpisodes_WhenTheSeriesHasNoSeasonsAboveZero()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (await HasMissingEpisodesAfterSyncAsync([], ct)).ShouldBeFalse();
    }
}
