using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.LibraryCheck;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.LibraryCheck;

public sealed class LibraryReplacerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>
{
    private const int SonarrSeriesId = 42;

    [Fact]
    public async Task EpisodeWithAnExhaustedDownload_IsSkippedAndTheOtherRowIsQueued()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using (AsyncServiceScope seedScope = factory.Services.CreateAsyncScope())
        {
            RuvarrDbContext seedContext = seedScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            RuvProgram program = new RuvProgramBuilder().WithRuvId(75101).WithName("Eplabær").WithMultipleEpisodes().Build();
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(751001).Build());
            RuvEpisode exhausted = AddEpisode(program, "exhausted", tvdbId: 101);
            AddEpisode(program, "valid", tvdbId: 102);
            seedContext.Set<RuvProgram>().Add(program);
            seedContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(exhausted).Exhausted().Build());
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        ISonarrClient sonarr = Substitute.For<ISonarrClient>();
        sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(new[] { InSonarr(101), InSonarr(102) });
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        LibraryReplacer sut = new(dbContext, sonarr, NullLogger<LibraryReplacer>.Instance);

        // Act
        LibraryReplaceOutcome outcome = await sut.ReplaceAsync([Row("exhausted", 101), Row("valid", 102)], cancellationToken);

        // Assert
        outcome.Rows.Select(r => r.EpisodeRuvId).ShouldBe(["valid"]);
        outcome.ChangedCount.ShouldBe(1);
        (await dbContext.Set<DownloadQueueItem>().AsNoTracking()
            .Select(i => new { i.Episode.RuvId, i.Status })
            .OrderBy(i => i.RuvId)
            .ToListAsync(cancellationToken))
            .Select(i => (i.RuvId, i.Status))
            .ShouldBe([("exhausted", DownloadQueueStatus.Exhausted), ("valid", DownloadQueueStatus.Pending)]);
    }

    private static RuvEpisode AddEpisode(RuvProgram program, string ruvId, int tvdbId)
    {
        program.TryAddEpisode(ruvId, new Uri($"http://ruv.test/{ruvId}.m3u8"), ruvId, "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
        RuvEpisode episode = program.Episodes[^1];
        episode.Match(tvdbId, 1, tvdbId % 100, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        return episode;
    }

    private static SonarrEpisode InSonarr(int tvdbId) => new(
        200 + tvdbId, SonarrSeriesId, tvdbId, 1, tvdbId % 100, true, true, 1000 + tvdbId,
        new SonarrEpisodeFile(1000 + tvdbId, "RUV", new SonarrMediaInfo("23:45", "1920x1080")));

    private static LibraryCheckRow Row(string ruvId, int tvdbId) => new(
        ruvId, 75101, "Eplabær", "S01E01", ruvId, 2.0, 3.0, LibraryCheckReason.Leftovers, null,
        SonarrSeriesId, [200 + tvdbId], EpisodeFileId: 1000 + tvdbId, LibrarySeconds: 1425);
}
