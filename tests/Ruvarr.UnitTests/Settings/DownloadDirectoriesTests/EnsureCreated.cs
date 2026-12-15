using Ruvarr.Settings;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Settings.DownloadDirectoriesTests;

public sealed class EnsureCreated : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-test-{Guid.NewGuid()}");
    private readonly RuvarrSettings _settings;
    private readonly RecordingLogger<EnsureCreated> _logger = new();

    public EnsureCreated()
    {
        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr",
            SonarrApiKey: "key")
        {
            DownloadsRoot = _tempRoot
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void WhenCreatable_CreatesAllFourDirectories()
    {
        DownloadDirectories.EnsureCreated(_settings, _logger);

        Directory.Exists(_settings.DownloadsRoot).ShouldBeTrue();
        Directory.Exists(_settings.ResolvedIncompleteDirectory).ShouldBeTrue();
        Directory.Exists(_settings.ResolvedEpisodeDownloadDirectory).ShouldBeTrue();
        Directory.Exists(_settings.ResolvedMovieDownloadDirectory).ShouldBeTrue();
        _logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void WhenOneFails_CreatesTheOthersAndLogsWarning()
    {
        Directory.CreateDirectory(_tempRoot);
        File.WriteAllText(_settings.ResolvedIncompleteDirectory, "blocker");

        DownloadDirectories.EnsureCreated(_settings, _logger);

        Directory.Exists(_settings.ResolvedEpisodeDownloadDirectory).ShouldBeTrue();
        Directory.Exists(_settings.ResolvedMovieDownloadDirectory).ShouldBeTrue();
        _logger.Entries.ShouldContain(e =>
            e.Level == LogLevel.Warning
            && e.Message.Contains(_settings.ResolvedIncompleteDirectory, StringComparison.Ordinal));
    }
}
