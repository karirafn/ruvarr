using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.RadarrImporterTests;

public sealed class ImportAsync : IDisposable
{
    private const int TmdbId = 771;
    private const int RadarrMovieId = 12;
    private const string FileName = "Home.Alone.1990-RUV.mp4";

    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly JsonDocument _quality = JsonDocument.Parse("""{"quality":{"id":4,"name":"HDTV-720p"},"revision":{"version":1}}""");
    private readonly JsonDocument _languages = JsonDocument.Parse("""[{"id":1,"name":"English"}]""");
    private readonly RadarrFolderCheckHealth _folderCheck = new();
    private readonly string _tempDownloadsRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-test-{Guid.NewGuid()}");
    private readonly RuvarrSettings _settings;

    public ImportAsync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settings = new(RadarrBaseAddress: "http://radarr", RadarrApiKey: "key")
        {
            DownloadsRoot = _tempDownloadsRoot
        };
    }

    public void Dispose()
    {
        _quality.Dispose();
        _languages.Dispose();
        if (Directory.Exists(_tempDownloadsRoot))
        {
            Directory.Delete(_tempDownloadsRoot, recursive: true);
        }
    }

    private void GivenCompletedFileOnDisk()
    {
        Directory.CreateDirectory(_settings.ResolvedMovieDownloadDirectory);
        File.WriteAllBytes(CompletedPath, []);
    }

    private void GivenFolderCheck(RadarrFolderCheckStatus status) =>
        _folderCheck.Record(new RadarrFolderCheckResult(status, _settings.ResolvedMovieDownloadDirectory, DateTimeOffset.UtcNow));

    private string CompletedPath => Path.Join(_settings.ResolvedMovieDownloadDirectory, FileName);

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private static async Task<(DownloadQueueItem Item, TmdbMovie Movie)> SeedDownloadingMovieAsync(RuvarrDbContext dbContext)
    {
        TmdbMovie movie = new TmdbMovieBuilder().WithId(TmdbId).WithName("Home Alone").WithYear(1990).Build();
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.TryAddEpisode("mov0001", new Uri("http://test.com"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        program.MatchTmdb(movie);
        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        item.MarkDownloading();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (item, movie);
    }

    private void ArrangeRadarrHoldsTheMovie(params RadarrMovie[] movies) =>
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(movies.Length == 0
                ? [new RadarrMovie(RadarrMovieId, TmdbId, HasFile: false, Monitored: true, IsAvailable: true)]
                : movies);

    private void ArrangeScanFinds(string path) =>
        _radarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new[] { new RadarrManualImportFile(path, _quality.RootElement.Clone(), _languages.RootElement.Clone()) });

    private async Task<DownloadQueueItem> RunImportAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        (DownloadQueueItem item, TmdbMovie movie) = await SeedDownloadingMovieAsync(dbContext);
        RadarrImporter sut = new(_radarr, dbContext, _folderCheck, NullLogger<RadarrImporter>.Instance);
        await sut.ImportAsync(item, movie, _settings, FileName, CompletedPath, TestContext.Current.CancellationToken);
        return item;
    }

    [Fact]
    public async Task PostsManualImport_WithPathMovieIdQualityLanguagesAndReleaseGroup()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds(Path.Join(_settings.ResolvedMovieDownloadDirectory, "home.alone.1990-ruv.mp4"));
        List<RadarrManualImportRequest> sent = [];
        _radarr.ManualImportFilesAsync(Arg.Do<IEnumerable<RadarrManualImportRequest>>(r => sent.AddRange(r)), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Downloading);
        await _radarr.Received(1).GetManualImportsAsync(_settings.ResolvedMovieDownloadDirectory, Arg.Any<CancellationToken>());
        RadarrManualImportRequest request = sent.ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.Path.ShouldBe(CompletedPath),
            () => request.MovieId.ShouldBe(RadarrMovieId),
            () => request.Quality.GetProperty("quality").GetProperty("name").GetString().ShouldBe("HDTV-720p"),
            () => request.Languages[0].GetProperty("name").GetString().ShouldBe("English"),
            () => request.ReleaseGroup.ShouldBe("RUV"));
    }

    [Fact]
    public async Task WhenRadarrAcceptsTheCommand_RecordsTheImportAsAwaited()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds(CompletedPath);
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        DateTime before = DateTime.UtcNow;

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.AwaitingImportSince.ShouldNotBeNull();
        item.AwaitingImportSince.Value.ShouldBeInRange(before, DateTime.UtcNow);
    }

    [Fact]
    public async Task TakesTheMovieIdOfTheMovieWithTheTmdbId_NotAnotherMovieRadarrReturns()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie(
            new RadarrMovie(99, 123, HasFile: false, Monitored: true, IsAvailable: true),
            new RadarrMovie(RadarrMovieId, TmdbId, HasFile: false, Monitored: true, IsAvailable: true));
        ArrangeScanFinds(CompletedPath);
        List<RadarrManualImportRequest> sent = [];
        _radarr.ManualImportFilesAsync(Arg.Do<IEnumerable<RadarrManualImportRequest>>(r => sent.AddRange(r)), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        // Act
        await RunImportAsync();

        // Assert
        sent.ShouldHaveSingleItem().MovieId.ShouldBe(RadarrMovieId);
    }

    [Fact]
    public async Task WhenRadarrDoesNotHoldTheMovie_SkipsTheImport_AndLeavesTheItemDownloading()
    {
        // Arrange
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>()).Returns(Array.Empty<RadarrMovie>());

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Downloading);
        item.RetryCount.ShouldBe(0);
        item.AwaitingImportSince.ShouldBeNull();
        await _radarr.DidNotReceive().GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _radarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenTheMovieLookupFails_MarksFailed()
    {
        // Arrange
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>()).Returns(ApiClientErrors.RequestFailed);

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Radarr movie lookup failed");
        item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified);
    }

    [Fact]
    public async Task WhenTheScanFails_MarksFailed()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie();
        _radarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiClientErrors.RequestFailed);

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Radarr manual import scan failed");
    }

    [Fact]
    public async Task WhenTheScanDoesNotIncludeTheFile_MarksFailed_WithoutPostingTheCommand()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds("/downloads/movies/Another.Movie.2001-RUV.mp4");

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Radarr scan did not include the file");
        item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified);
        await _radarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenTheScanListsOnlyAFileWhoseNameEndsWithTheFileName_MarksFailed_WithoutPostingTheCommand()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds("/downloads/movies/Not." + FileName);

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Radarr scan did not include the file");
        await _radarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(RadarrFolderCheckStatus.Failing)]
    [InlineData(RadarrFolderCheckStatus.Unknown)]
    public async Task WhenTheScanMissesAFileOnDiskAndTheFolderCheckIsNotPassing_MarksFailedAsRadarrCannotSeeTheFolder(RadarrFolderCheckStatus status)
    {
        // Arrange
        GivenFolderCheck(status);
        GivenCompletedFileOnDisk();
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds("/downloads/movies/Another.Movie.2001-RUV.mp4");

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.RadarrCannotSeeDownloadFolder),
            () => item.FailureReason.ShouldBe(
                $"Radarr can't see the download folder {_settings.ResolvedMovieDownloadDirectory}; retries when the folder check passes"));
    }

    [Fact]
    public async Task WhenTheScanMissesAFileOnDiskBeforeAnyFolderCheckHasRun_MarksFailedAsRadarrCannotSeeTheFolder()
    {
        // Arrange
        GivenCompletedFileOnDisk();
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds("/downloads/movies/Another.Movie.2001-RUV.mp4");

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.FailureKind.ShouldBe(DownloadFailureKind.RadarrCannotSeeDownloadFolder);
    }

    [Fact]
    public async Task WhenTheScanMissesAFileOnDiskWhileTheFolderCheckPasses_MarksFailedUnclassified()
    {
        // Arrange
        GivenFolderCheck(RadarrFolderCheckStatus.Passing);
        GivenCompletedFileOnDisk();
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds("/downloads/movies/Another.Movie.2001-RUV.mp4");

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified),
            () => item.FailureReason.ShouldBe("Radarr scan did not include the file"));
    }

    [Fact]
    public async Task WhenTheScanFailsWhileTheFolderCheckFails_MarksFailedUnclassified()
    {
        // Arrange
        GivenFolderCheck(RadarrFolderCheckStatus.Failing);
        GivenCompletedFileOnDisk();
        ArrangeRadarrHoldsTheMovie();
        _radarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiClientErrors.RequestFailed);

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified);
    }

    [Fact]
    public async Task WhenTheCommandFails_MarksFailed()
    {
        // Arrange
        ArrangeRadarrHoldsTheMovie();
        ArrangeScanFinds(CompletedPath);
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(ApiClientErrors.RequestFailed));

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Radarr manual import command failed");
        item.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenRadarrThrows_MarksFailed()
    {
        // Arrange
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));

        // Act
        DownloadQueueItem item = await RunImportAsync();

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Radarr import failed");
    }
}