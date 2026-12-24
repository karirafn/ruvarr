using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.IntegrationTests.Downloads;

public sealed class UnconfirmedImportTests(IntegrationTestFactory factory)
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
    public async Task RetryJob_FailsOnlyTheImportAcceptedMoreThanThirtyMinutesAgo()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvarrSettings settings = arrangeScope.ServiceProvider.GetRequiredService<ISettingsStore>().Current;

        RuvProgram program = RuvProgram.Create(910, "RÚV1", "Unconfirmed Import Program", null, multipleEpisodes: true);
        arrangeContext.Set<RuvProgram>().Add(program);
        await arrangeContext.SaveChangesAsync(cancellationToken);
        program.TryAddEpisode("UNCONF01", new Uri("https://example.com/1.mp4"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("UNCONF02", new Uri("https://example.com/2.mp4"), "Episode 2", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await arrangeContext.SaveChangesAsync(cancellationToken);

        DownloadQueueItem old = AcceptedImport(program.Episodes[0], settings);
        DownloadQueueItem young = AcceptedImport(program.Episodes[1], settings);
        arrangeContext.Set<DownloadQueueItem>().AddRange(old, young);
        await arrangeContext.SaveChangesAsync(cancellationToken);
        arrangeContext.Entry(old).Property(x => x.AwaitingImportSince).CurrentValue = DateTime.UtcNow.AddMinutes(-31);
        arrangeContext.Entry(young).Property(x => x.AwaitingImportSince).CurrentValue = DateTime.UtcNow.AddMinutes(-29);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        // Act
        await using (AsyncServiceScope actScope = factory.Services.CreateAsyncScope())
        {
            DownloadRetryJob sut = new(
                NullLogger<DownloadRetryJob>.Instance,
                actScope.ServiceProvider.GetRequiredService<RuvarrDbContext>(),
                actScope.ServiceProvider.GetRequiredService<ISettingsStore>());
            await sut.Execute(Substitute.For<IJobExecutionContext>(), cancellationToken);
        }

        // Assert
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        List<DownloadQueueItem> stored = await verifyContext.Set<DownloadQueueItem>()
            .OrderBy(x => x.Created)
            .ToListAsync(cancellationToken);
        stored.ShouldSatisfyAllConditions(
            () => stored[0].Status.ShouldBe(DownloadQueueStatus.Failed),
            () => stored[0].FailureReason.ShouldBe("Sonarr did not import the file"),
            () => stored[1].Status.ShouldBe(DownloadQueueStatus.Complete),
            () => stored[1].AwaitingImportSince.ShouldNotBeNull());
    }

    private static DownloadQueueItem AcceptedImport(RuvEpisode episode, RuvarrSettings settings)
    {
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkImportRequested();
        item.MarkDownloaded();

        Directory.CreateDirectory(DownloadFileStore.CompletedDirectory(settings, item.Kind));
        File.WriteAllText(DownloadFileStore.CompletedPath(settings, item.Kind, item.FileName!), "leftover");
        return item;
    }
}
