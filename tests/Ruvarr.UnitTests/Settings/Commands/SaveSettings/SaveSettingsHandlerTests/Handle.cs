using Microsoft.EntityFrameworkCore;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Jobs;
using Ruvarr.RadarrFolderCheck.Jobs;
using Ruvarr.RadarrWebhook;
using Ruvarr.RadarrWebhook.Jobs;
using Ruvarr.Settings;
using Ruvarr.Settings.Commands.SaveSettings;
using Ruvarr.SonarrFolderCheck.Jobs;
using Ruvarr.SonarrWebhook;
using Ruvarr.SonarrWebhook.Jobs;

using Shouldly;

namespace Ruvarr.UnitTests.Settings.Commands.SaveSettings.SaveSettingsHandlerTests;

public sealed class Handle
{
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly ISchedulerFactory _schedulerFactory = Substitute.For<ISchedulerFactory>();
    private readonly IScheduler _scheduler = Substitute.For<IScheduler>();

    public Handle()
    {
        _store.Current.Returns(RuvarrSettings.Empty);
        _schedulerFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(_scheduler);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "DbContext lifetime managed by test scope")]
    private SaveSettingsHandler CreateHandler()
    {
        DbContextOptions<RuvarrDbContext> options = new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        RuvarrDbContext dbContext = new(options, Substitute.For<IServiceProvider>());
        return new SaveSettingsHandler(_store, _schedulerFactory, dbContext);
    }

    [Fact]
    public async Task ReturnsErrorWhenSonarrBaseAddressIsRelativeUri()
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("/relative/path", UriKind.Relative), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.InvalidSonarrBaseAddress);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public async Task ReturnsErrorWhenSonarrBaseAddressSchemeIsNotHttpOrHttps(string url)
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri(url), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.InvalidSonarrBaseAddress);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsErrorWhenEpisodeSubdirectoryIsAbsolute()
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "/absolute/path", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.EpisodeSubdirectoryAbsolute);
    }

    [Fact]
    public async Task ReturnsErrorWhenMovieSubdirectoryIsAbsolute()
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "/absolute/path", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.MovieSubdirectoryAbsolute);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("  ")]
    public async Task ReturnsErrorWhenEpisodeSubdirectoryIsEmptyOrWhitespace(string value)
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", value, "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.EpisodeSubdirectoryEmpty);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("  ")]
    public async Task ReturnsErrorWhenMovieSubdirectoryIsEmptyOrWhitespace(string value)
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", value, [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.MovieSubdirectoryEmpty);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("../../../etc")]
    [InlineData("tv/../../etc")]
    [InlineData("..")]
    public async Task ReturnsErrorWhenEpisodeSubdirectoryTraversesOutsideDownloadsRoot(string value)
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", value, "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.EpisodeSubdirectoryTraversal);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("../../../etc")]
    [InlineData("movies/../../etc")]
    [InlineData("..")]
    public async Task ReturnsErrorWhenMovieSubdirectoryTraversesOutsideDownloadsRoot(string value)
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", value, [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.MovieSubdirectoryTraversal);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsSuccessWhenSubdirectoriesAreRelative()
    {
        // Arrange
        _store.Current.Returns(RuvarrSettings.Empty);
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "test-api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task PreservesExistingApiKeyWhenSentinelIsProvided()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(SonarrApiKey: "real-secret-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "****", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.SonarrApiKey == "real-secret-key"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreservesExistingTvdbApiKeyWhenSentinelIsProvided()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(TvdbApiKey: "real-tvdb-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "", "****", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.TvdbApiKey == "real-tvdb-key"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreservesExistingTmdbApiKeyWhenSentinelIsProvided()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(TmdbApiKey: "real-tmdb-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "", "", "****", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.TmdbApiKey == "real-tmdb-key"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SavesSettingsWhenAllFieldsAreValid()
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        Uri baseUrl = new("http://localhost:8989");
        SaveSettingsCommand command = new(baseUrl, "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s =>
                s.SonarrBaseAddress == "http://localhost:8989/" &&
                s.SonarrApiKey == "api-key" &&
                s.EpisodeDownloadDirectory == "tv" &&
                s.MovieDownloadDirectory == "movies"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SavesIgnoredProgramsToSettings()
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], ["Fréttir", "Kastljós"], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s =>
                s.IgnoredPrograms.Count == 2 &&
                s.IgnoredPrograms[0] == "Fréttir" &&
                s.IgnoredPrograms[1] == "Kastljós"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TriggersRuvEpisodesSyncJobWhenSonarrBecomesConfigured()
    {
        // Arrange
        _store.Current.Returns(RuvarrSettings.Empty);
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.Received(1).TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(RuvEpisodesSyncJob)),
            Arg.Is<JobDataMap?>(m => m == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotTriggerRuvEpisodesSyncJobWhenSonarrWasAlreadyConfigured()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://localhost:8989", SonarrApiKey: "existing-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.DidNotReceive().TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(RuvEpisodesSyncJob)),
            Arg.Any<JobDataMap?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotTriggerRuvEpisodesSyncJobWhenSonarrRemainsUnconfigured()
    {
        // Arrange
        _store.Current.Returns(RuvarrSettings.Empty);
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "", "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.DidNotReceive().TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(RuvEpisodesSyncJob)),
            Arg.Any<JobDataMap?>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("api-key")]
    public async Task TriggersSonarrWebhookReprobeReconcileOnSave(string sonarrApiKey)
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://localhost:8989", SonarrApiKey: "existing-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), sonarrApiKey, "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.Received(1).TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(SonarrWebhookReconcileJob)),
            Arg.Is<JobDataMap>(m => SonarrWebhookReconcileJob.ModeFrom(m) == SonarrWebhookReconcileMode.Reprobe),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TriggersRadarrWebhookReprobeReconcileOnSave()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://localhost:8989", SonarrApiKey: "existing-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], new Uri("http://localhost:7878"), "radarr-key");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.Received(1).TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(RadarrWebhookReconcileJob)),
            Arg.Is<JobDataMap>(m => RadarrWebhookReconcileJob.ModeFrom(m) == RadarrWebhookReconcileMode.Reprobe),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TriggersSonarrFolderCheckOnSave()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://localhost:8989", SonarrApiKey: "existing-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.Received(1).TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(SonarrFolderCheckJob)),
            Arg.Any<JobDataMap?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TriggersRadarrFolderCheckOnSave()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://localhost:8989", SonarrApiKey: "existing-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], new Uri("http://localhost:7878"), "radarr-key");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _scheduler.Received(1).TriggerJob(
            Arg.Is<JobKey>(k => k.Name == nameof(RadarrFolderCheckJob)),
            Arg.Any<JobDataMap?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotTriggerRuvEpisodesSyncJobOnValidationFailure()
    {
        // Arrange
        _store.Current.Returns(RuvarrSettings.Empty);
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("/relative/path", UriKind.Relative), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        await _scheduler.DidNotReceive().TriggerJob(
            Arg.Any<JobKey>(),
            Arg.Any<JobDataMap?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepsIslTranslationBackfillCompleteWhenSaving()
    {
        // Arrange
        _store.Current.Returns(RuvarrSettings.Empty with { IslTranslationBackfillComplete = true });
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.IslTranslationBackfillComplete),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepsDownloadsRootWhenSaving()
    {
        // Arrange
        _store.Current.Returns(RuvarrSettings.Empty with { DownloadsRoot = "/data/torrents" });
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        await sut.Handle(command, CancellationToken.None);

        // Assert
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.DownloadsRoot == "/data/torrents"),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("/relative/path", UriKind.Relative)]
    [InlineData("ftp://radarr.local", UriKind.Absolute)]
    [InlineData("file:///etc/passwd", UriKind.Absolute)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public async Task ReturnsErrorWhenRadarrBaseAddressIsNotAbsoluteHttpUri(string url, UriKind kind)
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], new Uri(url, kind), "radarr-key");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(SettingsErrors.InvalidRadarrBaseAddress);
        await _store.DidNotReceive().SaveAsync(Arg.Any<RuvarrSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SavesRadarrBaseAddressAndApiKey()
    {
        // Arrange
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], new Uri("http://radarr.local:7878"), "radarr-key");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s =>
                s.RadarrBaseAddress == "http://radarr.local:7878/" &&
                s.RadarrApiKey == "radarr-key"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SavesBlankRadarrBaseAddressAsEmpty()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(RadarrBaseAddress: "http://radarr.local:7878/", RadarrApiKey: "radarr-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "api-key", "", "", "tv", "movies", [], [], null, "");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.RadarrBaseAddress == "" && s.RadarrApiKey == "" && !s.IsRadarrConfigured),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreservesExistingRadarrApiKeyWhenSentinelIsProvided()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(RadarrApiKey: "real-radarr-key"));
        SaveSettingsHandler sut = CreateHandler();
        SaveSettingsCommand command = new(new Uri("http://localhost:8989"), "", "", "", "tv", "movies", [], [], new Uri("http://radarr.local:7878"), "****");

        // Act
        RuvarrResult result = await sut.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _store.Received(1).SaveAsync(
            Arg.Is<RuvarrSettings>(s => s.RadarrApiKey == "real-radarr-key"),
            Arg.Any<CancellationToken>());
    }
}
