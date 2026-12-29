using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Queries.GetMatchedTvdbEpisodeIds;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Programs.Queries;

public sealed class GetMatchedTvdbEpisodeIdsHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static void AddEpisode(RuvProgram program, string ruvId)
    {
        program.TryAddEpisode(ruvId, new Uri($"https://example.com/{ruvId}.mp4"), ruvId, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
    }

    private async Task<IReadOnlySet<int>> QueryAsync(int tvdbSeriesId, string ruvId, Func<RuvarrDbContext, CancellationToken, Task> seed)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await seed(dbContext, cancellationToken);
        IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>>>();
        return await handler.Handle(new GetMatchedTvdbEpisodeIdsQuery(tvdbSeriesId, ruvId), cancellationToken);
    }

    private static async Task SeedAsync(RuvarrDbContext dbContext, CancellationToken cancellationToken)
    {
        // Program A and B share series 9001; program C belongs to series 9002.
        TvdbSeries shared = TvdbSeries.Create(9001, "Shared");
        RuvProgram a = RuvProgram.Create(31001, "RÚV1", "A", null, multipleEpisodes: true);
        a.MatchTvdb(shared);
        RuvProgram b = RuvProgram.Create(31002, "RÚV1", "B", null, multipleEpisodes: true);
        b.MatchTvdb(shared);
        RuvProgram c = RuvProgram.Create(31003, "RÚV1", "C", null, multipleEpisodes: true);
        c.MatchTvdb(TvdbSeries.Create(9002, "Other"));
        dbContext.Set<RuvProgram>().AddRange(a, b, c);
        await dbContext.SaveChangesAsync(cancellationToken);

        AddEpisode(a, "A-1");
        AddEpisode(a, "A-2");
        AddEpisode(b, "B-1");
        AddEpisode(c, "C-1");
        await dbContext.SaveChangesAsync(cancellationToken);

        a.Episodes.Single(e => e.RuvId == "A-1").Match(501, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Manual);
        a.Episodes.Single(e => e.RuvId == "A-2").Match(502, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Manual);
        b.Episodes.Single(e => e.RuvId == "B-1").Match(502, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Manual);
        c.Episodes.Single(e => e.RuvId == "C-1").Match(503, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Manual);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    [Fact]
    public async Task ReturnsLinksOfOtherEpisodesInEveryProgramOfTheSeries()
    {
        IReadOnlySet<int> result = await QueryAsync(9001, "A-1", SeedAsync);

        result.ShouldBe([502], ignoreOrder: true);
    }

    [Fact]
    public async Task LeavesOutTheEditedEpisodesOwnLinks()
    {
        IReadOnlySet<int> result = await QueryAsync(9001, "B-1", SeedAsync);

        result.ShouldBe([501, 502], ignoreOrder: true);
    }

    [Fact]
    public async Task IgnoresOtherSeries()
    {
        IReadOnlySet<int> result = await QueryAsync(9002, "A-1", SeedAsync);

        result.ShouldBe([503]);
    }
}
