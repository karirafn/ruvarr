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

public sealed class SubtitlesSync
{
    private const int RuvProgramId = 57;
    private const string EpisodeId = "ep-sub1";
    private const string EpisodeTitle = "Episode title";

    private static readonly Uri EpisodeUri = new("http://ruv.is/stream.m3u8");
    private static readonly Uri StoredSubtitles = new("https://ruv.is/subs.vtt");

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");

    public SubtitlesSync()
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
            program.TryAddEpisode(EpisodeId, EpisodeUri, EpisodeTitle, "Some description", DateTime.UtcNow, TimeSpan.FromMinutes(30), subtitlesUrl: StoredSubtitles);
        }

        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private void ServeEpisode(Uri? subtitlesUrl)
    {
        RuvTvEpisode apiEpisode = new RuvTvEpisodeBuilder()
            .WithId(EpisodeId)
            .WithTitle(EpisodeTitle)
            .WithFile(EpisodeUri)
            .WithSubtitlesUrl(subtitlesUrl)
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder().WithId(RuvProgramId).WithEpisodes([apiEpisode]).Build());
        _syncQueue.Enqueue(RuvProgramId, "Test Program");
    }

    private RuvEpisodesSyncJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<RuvEpisodesSyncJob>.Instance,
        _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());

    private async Task<Uri?> SyncAndReadSubtitlesAsync(Uri? subtitlesUrl, CancellationToken cancellationToken)
    {
        ServeEpisode(subtitlesUrl);

        using (RuvarrDbContext actContext = CreateDbContext())
        {
            await CreateJob(actContext).Execute(_context, cancellationToken);
        }

        using RuvarrDbContext assertContext = CreateDbContext();
        RuvEpisode episode = await assertContext.Set<RuvEpisode>().SingleAsync(e => e.RuvId == EpisodeId, cancellationToken);
        return episode.SubtitlesUri;
    }

    private static Uri? ToUri(string? value) => value is null ? null : new Uri(value);

    [Theory]
    [InlineData("https://ruv.is/subs.vtt")]
    [InlineData(null)]
    public async Task WhenEpisodeIsNew_StoresSubtitlesUri(string? served)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: false, cancellationToken);

        // Act
        Uri? stored = await SyncAndReadSubtitlesAsync(ToUri(served), cancellationToken);

        // Assert
        stored.ShouldBe(ToUri(served));
    }

    [Theory]
    [InlineData("https://ruv.is/other-subs.vtt")]
    [InlineData(null)]
    public async Task WhenEpisodeExists_StoredSubtitlesUriFollowsRuv(string? served)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);

        // Act
        Uri? stored = await SyncAndReadSubtitlesAsync(ToUri(served), cancellationToken);

        // Assert
        stored.ShouldBe(ToUri(served));
    }

    [Fact]
    public async Task WhenEpisodeExistsWithoutSubtitles_StoresServedSubtitlesUri()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);
        await SyncAndReadSubtitlesAsync(null, cancellationToken);

        // Act
        Uri? stored = await SyncAndReadSubtitlesAsync(new Uri("https://ruv.is/subs.vtt"), cancellationToken);

        // Assert
        stored.ShouldBe(new Uri("https://ruv.is/subs.vtt"));
    }

    [Fact]
    public async Task WhenRuvServesSameSubtitlesUrl_EpisodeIsNotMarkedModified()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);
        ServeEpisode(new Uri("https://ruv.is/subs.vtt"));

        using RuvarrDbContext actContext = CreateDbContext();
        List<string> modifiedWhileSaving = [];
        actContext.SavingChanges += (_, _) => modifiedWhileSaving.AddRange(
            actContext.ChangeTracker.Entries<RuvEpisode>()
                .Where(e => e.State == EntityState.Modified)
                .Select(e => e.Entity.RuvId));

        // Act
        await CreateJob(actContext).Execute(_context, cancellationToken);

        // Assert
        modifiedWhileSaving.ShouldBeEmpty();
    }
}
