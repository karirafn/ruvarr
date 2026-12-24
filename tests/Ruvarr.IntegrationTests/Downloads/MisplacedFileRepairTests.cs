using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Downloads;

public sealed class MisplacedFileRepairTests(IntegrationTestFactory factory)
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
    public async Task Job_QueuesARepairOfTheMover_AndStoresTheFactOnTheMisplacedItem()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope arrangeScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext arrangeContext = arrangeScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvProgram program = RuvProgram.Create(920, "RÚV1", "Misplaced File Program", null, multipleEpisodes: true);
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).Build());
        arrangeContext.Set<RuvProgram>().Add(program);
        await arrangeContext.SaveChangesAsync(cancellationToken);
        program.TryAddEpisode("MISPL01", new Uri("https://example.com/1.mp4"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("MISPL02", new Uri("https://example.com/2.mp4"), "Episode 2", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.Episodes[0].Match(101, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        program.Episodes[1].Match(102, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        DownloadQueueItem misplaced = DownloadQueueItem.Create(program.Episodes[0]);
        misplaced.MarkDownloading();
        misplaced.MarkImportRequested([new ImportedEpisode(101, 1, 1)]);
        misplaced.MarkDownloaded();
        misplaced.ClearAwaitingImport();
        arrangeContext.Set<DownloadQueueItem>().Add(misplaced);
        await arrangeContext.SaveChangesAsync(cancellationToken);

        ISonarrClient sonarr = Substitute.For<ISonarrClient>();
        sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(new[] { SonarrSeriesBuilder.Build(id: 42, tvdbId: 5000) });
        sonarr.GetEpisodesAsync(42, Arg.Any<CancellationToken>()).Returns(new[]
        {
            new SonarrEpisode(201, 42, 101, 1, 2, HasFile: false, Monitored: true, EpisodeFileId: 0),
            new SonarrEpisode(202, 42, 102, 1, 1, HasFile: true, Monitored: true, EpisodeFileId: 77, EpisodeFile: new SonarrEpisodeFile(77, "RUV")),
        });
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));

        // Act
        await using (AsyncServiceScope actScope = factory.Services.CreateAsyncScope())
        {
            MisplacedFileRepairJob sut = new(
                NullLogger<MisplacedFileRepairJob>.Instance,
                actScope.ServiceProvider.GetRequiredService<RuvarrDbContext>(),
                sonarr,
                settingsStore);
            await sut.Execute(Substitute.For<IJobExecutionContext>(), cancellationToken);
        }

        // Assert
        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        RuvarrDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        List<DownloadQueueItem> stored = await verifyContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode)
            .OrderBy(x => x.Created)
            .ToListAsync(cancellationToken);
        stored.ShouldSatisfyAllConditions(
            () => stored.Count.ShouldBe(2),
            () => stored[0].MoverRedownloadQueuedAt.ShouldNotBeNull(),
            () => stored[1].IsRepair.ShouldBeTrue(),
            () => stored[1].Episode.RuvId.ShouldBe("MISPL01"));
    }
}
