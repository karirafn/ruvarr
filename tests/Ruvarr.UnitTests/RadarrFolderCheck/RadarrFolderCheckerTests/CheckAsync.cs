using System.Text.Json;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.Testing.Logging;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrFolderCheck.RadarrFolderCheckerTests;

public sealed class CheckAsync : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly RadarrFolderCheckHealth _health = new();
    private readonly IDomainEventBroadcaster _broadcaster = Substitute.For<IDomainEventBroadcaster>();
    private readonly RecordingLogger<RadarrFolderChecker> _logger = new();
    private readonly string _downloadsRoot;
    private readonly RuvarrSettings _settings;

    public CheckAsync()
    {
        _downloadsRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_downloadsRoot);
        _settings = new RuvarrSettings(RadarrBaseAddress: "http://radarr:7878/", RadarrApiKey: "key", MovieDownloadDirectory: "movies")
        {
            DownloadsRoot = _downloadsRoot,
        };
        _settingsStore.Current.Returns(_settings);
    }

    private string Folder => _settings.ResolvedMovieDownloadDirectory;

    private string ProbePath => Path.Join(Folder, RadarrFolderChecker.ProbeFileName);

    public void Dispose()
    {
        if (Directory.Exists(_downloadsRoot))
        {
            Directory.Delete(_downloadsRoot, recursive: true);
        }
    }

    private RadarrFolderChecker CreateSut() =>
        new(_settingsStore, _radarr, _health, _broadcaster, new FixedTimeProvider(Now), _logger);

    private void GivenScanLists(params string[] paths) =>
        _radarr.GetManualImportsAsync(Folder, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrManualImportFile>>(paths.Select(ImportFile).ToList()));

    private static RadarrManualImportFile ImportFile(string path)
    {
        using JsonDocument quality = JsonDocument.Parse("{}");
        using JsonDocument languages = JsonDocument.Parse("[]");
        return new(path, quality.RootElement.Clone(), languages.RootElement.Clone());
    }

    [Fact]
    public async Task RecordsPassing_WhenScanListsTheProbeFile()
    {
        // Arrange
        GivenScanLists("/downloads/movies/Other.2001-RUV.mp4", $"/downloads/movies/{RadarrFolderChecker.ProbeFileName}");

        // Act
        RadarrFolderCheckResult result = await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBe(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Passing, Folder, Now));
        _health.LastResult.ShouldBe(result);
    }

    [Fact]
    public async Task RecordsFailing_WhenScanSucceedsWithoutTheProbeFile()
    {
        // Arrange
        GivenScanLists("/downloads/movies/Other.2001-RUV.mp4");

        // Act
        RadarrFolderCheckResult result = await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBe(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Failing, Folder, Now));
        _health.LastResult.ShouldBe(result);
    }

    [Fact]
    public async Task RecordsFailing_WhenScanListsOnlyAFileWhoseNameEndsWithTheProbeFileName()
    {
        // Arrange
        GivenScanLists($"/downloads/movies/not-{RadarrFolderChecker.ProbeFileName}");

        // Act
        RadarrFolderCheckResult result = await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        result.Status.ShouldBe(RadarrFolderCheckStatus.Failing);
    }

    [Fact]
    public async Task RecordsUnknown_WhenScanFails()
    {
        // Arrange
        _radarr.GetManualImportsAsync(Folder, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrManualImportFile>>(ApiClientErrors.RequestFailed));

        // Act
        RadarrFolderCheckResult result = await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBe(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Unknown, Folder, Now));
        _health.LastResult.ShouldBe(result);
    }

    [Fact]
    public async Task ReturnsUnknownWithoutScanning_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settingsStore.Current.Returns(_settings with { RadarrApiKey = "" });

        // Act
        RadarrFolderCheckResult result = await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        result.Status.ShouldBe(RadarrFolderCheckStatus.Unknown);
        await _radarr.DidNotReceive().GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        File.Exists(ProbePath).ShouldBeFalse();
    }

    [Fact]
    public async Task ClearsHealth_WhenRadarrIsNoLongerConfigured()
    {
        // Arrange
        GivenScanLists(ProbePath);
        await CreateSut().CheckAsync(TestContext.Current.CancellationToken);
        _settingsStore.Current.Returns(_settings with { RadarrBaseAddress = "" });

        // Act
        await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        _health.LastResult.ShouldBeNull();
        _health.Status.ShouldBe(RadarrFolderCheckStatus.Unknown);
    }

    [Fact]
    public async Task RecordsUnknownAndLogsError_WhenProbeFileCannotBeWritten()
    {
        // Arrange: a file where the movie subfolder should be makes the folder uncreatable.
        await File.WriteAllTextAsync(Folder, "not a directory", TestContext.Current.CancellationToken);

        // Act
        RadarrFolderCheckResult result = await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        result.Status.ShouldBe(RadarrFolderCheckStatus.Unknown);
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Error);
        await _radarr.DidNotReceive().GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WritesEmptyProbeFileBeforeScanning()
    {
        // Arrange
        long? sizeDuringScan = null;
        _radarr.GetManualImportsAsync(Folder, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                sizeDuringScan = File.Exists(ProbePath) ? new FileInfo(ProbePath).Length : null;
                return new Result<IReadOnlyList<RadarrManualImportFile>>(Array.Empty<RadarrManualImportFile>());
            });

        // Act
        await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        sizeDuringScan.ShouldBe(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletesProbeFileAfterScan(bool listed)
    {
        // Arrange
        if (listed)
        {
            GivenScanLists(ProbePath);
        }
        else
        {
            GivenScanLists();
        }

        // Act
        await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        File.Exists(ProbePath).ShouldBeFalse();
    }

    [Fact]
    public async Task DeletesProbeFile_WhenScanThrows()
    {
        // Arrange
        _radarr.GetManualImportsAsync(Folder, Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => CreateSut().CheckAsync(TestContext.Current.CancellationToken));

        // Assert
        File.Exists(ProbePath).ShouldBeFalse();
    }

    [Fact]
    public async Task PublishesRadarrFolderCheckedEvent()
    {
        // Arrange
        GivenScanLists();

        // Act
        await CreateSut().CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        _broadcaster.Received(1).Publish(Arg.Any<RadarrFolderCheckedEvent>());
    }
}
