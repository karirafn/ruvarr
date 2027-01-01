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

public sealed class DescriptionSync
{
    private const int RuvProgramId = 58;
    private const string EpisodeId = "ep-desc1";
    private const string EpisodeTitle = "Episode title";

    private static readonly Uri EpisodeUri = new("http://ruv.is/stream.m3u8");

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");

    public DescriptionSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(Array.Empty<Series>()));
        _sonarr.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MissingEpisode>());
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .UseSnakeCaseNamingConvention()
            .Options,
        _serviceProvider);

    private async Task SeedProgramAsync(bool withEpisode, CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        await seedContext.Database.EnsureCreatedAsync(cancellationToken);

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(RuvProgramId)
            .WithMultipleEpisodes()
            .Build();
        if (withEpisode)
        {
            program.TryAddEpisode(EpisodeId, EpisodeUri, EpisodeTitle, "Stored description", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        }

        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<string> SyncAndReadDescriptionAsync(string[] served, CancellationToken cancellationToken)
    {
        RuvTvEpisode apiEpisode = new RuvTvEpisodeBuilder()
            .WithId(EpisodeId)
            .WithTitle(EpisodeTitle)
            .WithFile(EpisodeUri)
            .WithDescription(served)
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder().WithId(RuvProgramId).WithEpisodes([apiEpisode]).Build());
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        using (RuvarrDbContext actContext = CreateDbContext())
        {
            await new RuvEpisodesSyncJob(
                NullLogger<RuvEpisodesSyncJob>.Instance,
                _ruv, actContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures())
                .Execute(_context, cancellationToken);
        }

        using RuvarrDbContext assertContext = CreateDbContext();
        RuvEpisode episode = await assertContext.Set<RuvEpisode>().SingleAsync(e => e.RuvId == EpisodeId, cancellationToken);
        return episode.Description;
    }

    [Theory]
    [InlineData(new[] { "A", "", "B" }, "A\n\nB")]
    [InlineData(new[] { "A", "B" }, "A\nB")]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "", "" }, "")]
    [InlineData(new[] { "", "A", "", "" }, "A")]
    [InlineData(new[] { "  ", "A", "\t" }, "A")]
    public async Task WhenEpisodeIsNew_StoresEveryEntryAsALine(string[] served, string expected)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: false, cancellationToken);

        // Act
        string stored = await SyncAndReadDescriptionAsync(served, cancellationToken);

        // Assert
        stored.ShouldBe(expected);
    }

    [Theory]
    [InlineData(new[] { "Stored description", "Second line" }, "Stored description\nSecond line")]
    [InlineData(new string[0], "")]
    public async Task WhenEpisodeExists_StoredDescriptionFollowsRuv(string[] served, string expected)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);

        // Act
        string stored = await SyncAndReadDescriptionAsync(served, cancellationToken);

        // Assert
        stored.ShouldBe(expected);
    }
}
