using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.DownloadQueueProcessorTests;

public sealed class MovieItems : IDisposable
{
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-mi-{Guid.NewGuid()}");

    public MovieItems()
    {
        Directory.CreateDirectory(_tempRoot);
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "radarr-key")
        {
            DownloadsRoot = _tempRoot
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private DownloadQueueProcessor CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<DownloadQueueProcessor>.Instance,
        dbContext, _ffmpeg, Substitute.For<IRuvStreamInspector>(), _settingsStore,
        new DownloadProgressNotifier(Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System),
        new DownloadFileStore(NullLogger<DownloadFileStore>.Instance),
        new SonarrImporter(Substitute.For<ISonarrClient>(), dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance));

    [Fact]
    public async Task PendingItemOfAMovieMatchedProgram_StaysPendingAndUntouched()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Pending);
        _ffmpeg.ReceivedCalls().ShouldBeEmpty();
    }
}