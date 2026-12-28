using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.Testing.Builders;

namespace Ruvarr.UnitTests.Jobs.DownloadQueueProcessorTests;

public sealed class ChangedUriRetry : IDisposable
{
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-cu-{Guid.NewGuid()}");

    public ChangedUriRetry()
    {
        Directory.CreateDirectory(_tempRoot);
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _ffmpeg
            .DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => File.WriteAllTextAsync(callInfo.ArgAt<string>(1), "data", callInfo.ArgAt<CancellationToken>(4)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task RetryOfFailedItem_DownloadsFromTheAddressTheSyncDelivered()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key")
        {
            DownloadsRoot = _tempRoot
        });
        IRuvStreamInspector streamInspector = Substitute.For<IRuvStreamInspector>();
        streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028,mp4a.40.2"));

        using RuvarrDbContext dbContext = new(
            new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            _serviceProvider);
        RuvProgram program = new RuvProgramBuilder().WithRuvId(2).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/old.m3u8"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        item.MarkDownloading();
        item.MarkFailed("stream gone");
        await dbContext.SaveChangesAsync(cancellationToken);

        Uri newUri = new("http://test.com/new.m3u8");
        program.TryAddEpisode("ep0001", newUri, "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        item.RetryNow();
        await dbContext.SaveChangesAsync(cancellationToken);

        DownloadQueueProcessor sut = new(
            NullLogger<DownloadQueueProcessor>.Instance,
            dbContext, _ffmpeg, streamInspector, settingsStore,
            new DownloadProgressNotifier(Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System),
            new DownloadFileStore(NullLogger<DownloadFileStore>.Instance),
            new SonarrImporter(Substitute.For<ISonarrClient>(), dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
            new RadarrImporter(Substitute.For<IRadarrClient>(), dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
            new ConfigurationBuilder().Build());

        // Act
        await sut.Execute(_context, cancellationToken);

        // Assert
        await _ffmpeg.Received(1).DownloadAsync(
            newUri, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>());
    }
}
