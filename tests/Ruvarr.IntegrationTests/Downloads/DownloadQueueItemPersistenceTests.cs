using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Downloads;

public sealed class DownloadQueueItemPersistenceTests(IntegrationTestFactory factory)
    : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task WhenFailedItemSaved_RetryFieldsRoundTrip()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(900, "RÚV1", "Persistence Test Program", null, multipleEpisodes: true);
        arrangeContext.Set<RuvProgram>().Add(program);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("PERSIST01", new Uri("https://example.com/ep.mp4"), "Episode 1", "Desc",
            DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await arrangeContext.SaveChangesAsync(cancellationToken);

        RuvEpisode episode = program.Episodes[0];
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkFailed("FFmpeg download failed");

        arrangeContext.Set<DownloadQueueItem>().Add(item);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        // Act
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem saved = await verifyContext.Set<DownloadQueueItem>()
            .Where(x => x.Status == DownloadQueueStatus.Failed)
            .FirstAsync(cancellationToken);

        // Assert
        saved.ShouldSatisfyAllConditions(
            () => saved.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => saved.RetryCount.ShouldBe(1),
            () => saved.FailureReason.ShouldBe("FFmpeg download failed"),
            () => saved.NextRetryAt.ShouldNotBeNull());
    }

    [Fact]
    public async Task WhenExhaustedItemSaved_StatusAndRetryCountRoundTrip()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(901, "RÚV1", "Persistence Test Program 2", null, multipleEpisodes: true);
        arrangeContext.Set<RuvProgram>().Add(program);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("PERSIST02", new Uri("https://example.com/ep.mp4"), "Episode 2", "Desc",
            DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await arrangeContext.SaveChangesAsync(cancellationToken);

        RuvEpisode episode = program.Episodes[0];
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();

        // Exhaust all retries (MaxRetries + 1 calls to MarkFailed)
        for (int i = 0; i <= RetrySchedule.MaxRetries; i++)
        {
            item.MarkFailed("persistent failure");
        }

        arrangeContext.Set<DownloadQueueItem>().Add(item);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        // Act
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem saved = await verifyContext.Set<DownloadQueueItem>()
            .Where(x => x.Status == DownloadQueueStatus.Exhausted)
            .FirstAsync(cancellationToken);

        // Assert
        saved.ShouldSatisfyAllConditions(
            () => saved.Status.ShouldBe(DownloadQueueStatus.Exhausted),
            () => saved.RetryCount.ShouldBe(RetrySchedule.MaxRetries + 1),
            () => saved.NextRetryAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenClassifiedFailureSaved_FailureKindRoundTrips()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvEpisode episode = await AddEpisodeAsync(arrangeContext, "PERSIST05", cancellationToken);

        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkFailed("folder not visible", DownloadFailureKind.SonarrCannotSeeDownloadFolder);
        arrangeContext.Set<DownloadQueueItem>().Add(item);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        // Act
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem saved = await verifyContext.Set<DownloadQueueItem>().SingleAsync(cancellationToken);

        // Assert
        saved.FailureKind.ShouldBe(DownloadFailureKind.SonarrCannotSeeDownloadFolder);
    }

    [Fact]
    public async Task WhenAcceptedImportSaved_AwaitingImportSinceRoundTrips()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvEpisode episode = await AddEpisodeAsync(arrangeContext, "PERSIST06", cancellationToken);

        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkImportRequested();
        item.MarkDownloaded();
        arrangeContext.Set<DownloadQueueItem>().Add(item);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        // Act
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem saved = await verifyContext.Set<DownloadQueueItem>().SingleAsync(cancellationToken);

        // Assert
        saved.ShouldSatisfyAllConditions(
            () => saved.Status.ShouldBe(DownloadQueueStatus.Complete),
            () => saved.AwaitingImportSince.ShouldBe(item.AwaitingImportSince));
    }

    [Fact]
    public async Task WhenSecondUnfinishedItemSavedForEpisode_UniqueIndexRejectsIt()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvEpisode episode = await AddEpisodeAsync(dbContext, "PERSIST03", cancellationToken);

        dbContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(episode).Failed("reason").Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(episode));
        DbUpdateException exception = await Should.ThrowAsync<DbUpdateException>(
            () => dbContext.SaveChangesAsync(cancellationToken));

        // Assert
        SqliteException inner = exception.InnerException.ShouldBeOfType<SqliteException>();
        inner.SqliteExtendedErrorCode.ShouldBe(SqliteUniqueConstraintErrorCode);
    }

    [Fact]
    public async Task WhenCompleteItemsExistForEpisode_UnfinishedItemCanBeSaved()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvEpisode episode = await AddEpisodeAsync(dbContext, "PERSIST04", cancellationToken);

        dbContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(episode).Downloaded().Build());
        dbContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(episode).Downloaded().Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(episode));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        (await dbContext.Set<DownloadQueueItem>().CountAsync(cancellationToken)).ShouldBe(3);
    }

    [Fact]
    public async Task WhenAcceptedImportSaved_ImportedEpisodesRoundTrip()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SaveImportedItemAsync("PERSIST07", [new ImportedEpisode(5002, 1, 2), new ImportedEpisode(5001, 0, 1)], cancellationToken);

        // Act
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem saved = await verifyContext.Set<DownloadQueueItem>().SingleAsync(cancellationToken);

        // Assert
        saved.ImportedEpisodes.ShouldBe([new ImportedEpisode(5002, 1, 2), new ImportedEpisode(5001, 0, 1)], ignoreOrder: true);
    }

    [Fact]
    public async Task WhenAnInterruptedItemImportsAgain_ImportedEpisodesAreReplaced()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SaveImportedItemAsync("PERSIST08", [new ImportedEpisode(5001, 1, 1), new ImportedEpisode(5002, 1, 2)], cancellationToken);

        await using (AsyncServiceScope actScope = factory.Services.CreateAsyncScope())
        {
            RuvarrDbContext actContext = actScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            DownloadQueueItem loaded = await actContext.Set<DownloadQueueItem>()
                .Include(x => x.Episode)
                    .ThenInclude(x => x.Program)
                .SingleAsync(cancellationToken);

            // Act
            loaded.MarkInterrupted();
            loaded.MarkDownloading();
            loaded.MarkImportRequested([new ImportedEpisode(5003, 2, 1)]);
            await actContext.SaveChangesAsync(cancellationToken);
        }

        // Assert
        (await StoredImportedEpisodesAsync(cancellationToken)).ShouldBe([new ImportedEpisode(5003, 2, 1)]);
    }

    [Fact]
    public async Task WhenAnImportedItemFails_ImportedEpisodesAreDeleted()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SaveImportedItemAsync("PERSIST09", [new ImportedEpisode(5001, 1, 1)], cancellationToken);

        await using (AsyncServiceScope actScope = factory.Services.CreateAsyncScope())
        {
            RuvarrDbContext actContext = actScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            DownloadQueueItem loaded = await actContext.Set<DownloadQueueItem>().Include(x => x.Episode).SingleAsync(cancellationToken);

            // Act
            loaded.MarkFailed("Sonarr did not import the file");
            await actContext.SaveChangesAsync(cancellationToken);
        }

        // Assert
        (await StoredImportedEpisodesAsync(cancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAnItemIsDeleted_ItsImportedEpisodesAreDeleted()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SaveImportedItemAsync("PERSIST10", [new ImportedEpisode(5001, 1, 1)], cancellationToken);

        await using (AsyncServiceScope actScope = factory.Services.CreateAsyncScope())
        {
            RuvarrDbContext actContext = actScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

            // Act
            await actContext.Set<DownloadQueueItem>().ExecuteDeleteAsync(cancellationToken);
        }

        // Assert
        (await StoredImportedEpisodesAsync(cancellationToken)).ShouldBeEmpty();
    }

    private async Task SaveImportedItemAsync(
        string episodeRuvId, IReadOnlyList<ImportedEpisode> importedEpisodes, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvEpisode episode = await AddEpisodeAsync(arrangeContext, episodeRuvId, cancellationToken);

        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkImportRequested(importedEpisodes);
        arrangeContext.Set<DownloadQueueItem>().Add(item);
        await arrangeContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<ImportedEpisode>> StoredImportedEpisodesAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await verifyContext.Set<ImportedEpisode>().ToListAsync(cancellationToken);
    }

    private const int SqliteUniqueConstraintErrorCode = 2067;

    private static async Task<RuvEpisode> AddEpisodeAsync(RuvarrDbContext dbContext, string episodeRuvId, CancellationToken cancellationToken)
    {
        RuvProgram program = RuvProgram.Create(901, "RÚV1", "Persistence Test Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode(episodeRuvId, new Uri("https://example.com/ep.mp4"), "Episode 1", "Desc",
            DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        return program.Episodes[0];
    }
}
