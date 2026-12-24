using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrFolderCheck.RadarrFolderCheckRequeuerTests;

public sealed class RequeueAsync
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private const string Folder = "/downloads/movies";

    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public RequeueAsync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private static RadarrFolderCheckResult Result(RadarrFolderCheckStatus status) => new(status, Folder, Now);

    private static RuvEpisode MissingMovie() =>
        new RuvEpisodeBuilder().BuildMovieWithRadarrStatus(RadarrMovieStatus.Missing);

    private static DownloadQueueItemBuilder FailedBecauseRadarrCannotSeeFolder() =>
        new DownloadQueueItemBuilder()
            .WithEpisode(MissingMovie())
            .WithFailureKind(DownloadFailureKind.RadarrCannotSeeDownloadFolder)
            .Failed("Radarr can't see the download folder");

    private async Task SeedAsync(DownloadQueueItem item)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        seedContext.Set<DownloadQueueItem>().Add(item);
        await seedContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<DownloadQueueItem> RequeueAndReloadAsync(RadarrFolderCheckStatus status)
    {
        using (RuvarrDbContext dbContext = CreateDbContext())
        {
            await new RadarrFolderCheckRequeuer(dbContext, NullLogger<RadarrFolderCheckRequeuer>.Instance)
                .RequeueAsync(Result(status), TestContext.Current.CancellationToken);
        }

        using RuvarrDbContext verifyContext = CreateDbContext();
        return await verifyContext.Set<DownloadQueueItem>().SingleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RequeuesFailedItem_KeepingRetryCount_WhenCheckPasses()
    {
        // Arrange
        await SeedAsync(FailedBecauseRadarrCannotSeeFolder().Build());

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Pending),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified),
            () => item.RetryCount.ShouldBe(1));
    }

    [Fact]
    public async Task RequeuesExhaustedItem_WhenCheckPasses()
    {
        // Arrange
        await SeedAsync(FailedBecauseRadarrCannotSeeFolder().Exhausted().Build());

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Pending),
            () => item.RetryCount.ShouldBe(RetrySchedule.MaxRetries + 1));
    }

    [Theory]
    [InlineData(RadarrFolderCheckStatus.Unknown)]
    [InlineData(RadarrFolderCheckStatus.Failing)]
    public async Task LeavesItemFailed_WhenCheckDoesNotPass(RadarrFolderCheckStatus status)
    {
        // Arrange
        await SeedAsync(FailedBecauseRadarrCannotSeeFolder().Build());

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(status);

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.RadarrCannotSeeDownloadFolder));
    }

    [Fact]
    public async Task LeavesUnclassifiedFailure_WhenCheckPasses()
    {
        // Arrange
        await SeedAsync(new DownloadQueueItemBuilder().WithEpisode(MissingMovie()).Failed("ffmpeg download failed").Build());

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
    }

    [Fact]
    public async Task LeavesSonarrFolderFailure_WhenCheckPasses()
    {
        // Arrange
        await SeedAsync(new DownloadQueueItemBuilder()
            .WithEpisode(new RuvEpisodeBuilder().BuildMatchedWithStatus(SonarrEpisodeStatus.Missing))
            .WithFailureKind(DownloadFailureKind.SonarrCannotSeeDownloadFolder)
            .Failed("Sonarr can't see the download folder")
            .Build());

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
    }

    [Fact]
    public async Task LeavesSupersededItemForDismissal_WhenCheckPasses()
    {
        // Arrange
        await SeedAsync(FailedBecauseRadarrCannotSeeFolder()
            .WithEpisode(new RuvEpisodeBuilder().BuildMovieWithRadarrStatus(RadarrMovieStatus.Downloaded))
            .Build());

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.RadarrCannotSeeDownloadFolder));
    }

    [Fact]
    public async Task RequeuesAgainOnTheNextPassingCheck_WhenTheItemFailedForTheSameReasonInBetween()
    {
        // Arrange: level-triggered, so two Passing results in a row both re-queue.
        await SeedAsync(FailedBecauseRadarrCannotSeeFolder().Build());
        await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);
        using (RuvarrDbContext failContext = CreateDbContext())
        {
            DownloadQueueItem requeued = await failContext.Set<DownloadQueueItem>().Include(x => x.Episode).SingleAsync(TestContext.Current.CancellationToken);
            requeued.MarkFailed("Radarr can't see the download folder", DownloadFailureKind.RadarrCannotSeeDownloadFolder);
            await failContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        DownloadQueueItem item = await RequeueAndReloadAsync(RadarrFolderCheckStatus.Passing);

        // Assert
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Pending),
            () => item.RetryCount.ShouldBe(2));
    }
}
