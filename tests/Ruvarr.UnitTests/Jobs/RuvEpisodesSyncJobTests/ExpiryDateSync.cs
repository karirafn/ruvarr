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

public sealed class ExpiryDateSync
{
    private const int RuvProgramId = 57;
    private const string EpisodeId = "ep-exp1";
    private const string EpisodeTitle = "Episode title";

    private static readonly Uri EpisodeUri = new("http://ruv.is/stream.m3u8");
    private static readonly DateOnly StoredExpiry = new(2026, 12, 31);

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");

    public ExpiryDateSync()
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
            program.TryAddEpisode(EpisodeId, EpisodeUri, EpisodeTitle, "Some description", DateTime.UtcNow, TimeSpan.FromMinutes(30), StoredExpiry);
        }

        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private void ServeEpisode(DateOnly? fileExpires)
    {
        RuvTvEpisode apiEpisode = new RuvTvEpisodeBuilder()
            .WithId(EpisodeId)
            .WithTitle(EpisodeTitle)
            .WithFile(EpisodeUri)
            .WithFileExpires(fileExpires)
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder().WithId(RuvProgramId).WithEpisodes([apiEpisode]).Build());
        _syncQueue.Enqueue(RuvProgramId, "Test Program");
    }

    private RuvEpisodesSyncJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<RuvEpisodesSyncJob>.Instance,
        _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());

    private async Task<DateOnly?> SyncAndReadExpiryAsync(DateOnly? fileExpires, CancellationToken cancellationToken)
    {
        ServeEpisode(fileExpires);

        using (RuvarrDbContext actContext = CreateDbContext())
        {
            await CreateJob(actContext).Execute(_context, cancellationToken);
        }

        using RuvarrDbContext assertContext = CreateDbContext();
        RuvEpisode episode = await assertContext.Set<RuvEpisode>().SingleAsync(e => e.RuvId == EpisodeId, cancellationToken);
        return episode.ExpiryDate;
    }

    private static DateOnly? ParseDate(string? value) =>
        value is null ? null : DateOnly.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-12-31", "2026-12-31")]
    [InlineData("9999-12-31", null)]
    [InlineData(null, null)]
    public async Task WhenEpisodeIsNew_StoresExpiryDate(string? fileExpires, string? expected)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: false, cancellationToken);

        // Act
        DateOnly? stored = await SyncAndReadExpiryAsync(ParseDate(fileExpires), cancellationToken);

        // Assert
        stored.ShouldBe(ParseDate(expected));
    }

    [Theory]
    [InlineData("2027-01-15", "2027-01-15")]
    [InlineData("9999-12-31", null)]
    [InlineData(null, null)]
    public async Task WhenEpisodeExists_StoredExpiryDateFollowsRuv(string? fileExpires, string? expected)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);

        // Act
        DateOnly? stored = await SyncAndReadExpiryAsync(ParseDate(fileExpires), cancellationToken);

        // Assert
        stored.ShouldBe(ParseDate(expected));
    }

    [Fact]
    public async Task WhenEpisodeExistsWithoutExpiryDate_StoresServedDate()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);
        await SyncAndReadExpiryAsync(null, cancellationToken);

        // Act
        DateOnly? stored = await SyncAndReadExpiryAsync(new DateOnly(2026, 12, 31), cancellationToken);

        // Assert
        stored.ShouldBe(new DateOnly(2026, 12, 31));
    }

    [Fact]
    public async Task WhenRuvServesSameDate_EpisodeIsNotMarkedModified()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedProgramAsync(withEpisode: true, cancellationToken);
        ServeEpisode(StoredExpiry);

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
