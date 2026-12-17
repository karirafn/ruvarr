using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Dashboard;
using Ruvarr.Dashboard.Queries.GetPipelineHealth;
using Ruvarr.Programs.Domain;
using Ruvarr.SonarrWebhook;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Dashboard.Queries;

public sealed class GetPipelineHealthHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task ShowsEveryStageUnknown_WhenSettingsAreNotReady()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();

        // Act
        PipelineHealth health = await Handler(scope).Handle(new GetPipelineHealthQuery(), cancellationToken);

        // Assert
        health.IsReady.ShouldBeFalse();
        health.SonarrWebhook.Status.ShouldBe(SonarrWebhookStatus.NotConfigured);
        Enum.GetValues<PipelineStage>().Select(health.StatusOf).ShouldAllBe(s => s == StageStatus.Unknown);
    }

    [Fact]
    public async Task CountsPendingRetryingAndExhaustedDownloads()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = new RuvProgramBuilder().WithRuvId(4001).WithMultipleEpisodes().Build();
        foreach (string id in new[] { "p1", "p2", "f1", "x1", "c1" })
        {
            program.TryAddEpisode(id, new Uri("http://test.com"), $"Title {id}", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        }

        dbContext.Add(program);
        RuvEpisode Episode(string id) => program.Episodes.Single(e => e.RuvId == id);
        dbContext.AddRange(
            new DownloadQueueItemBuilder().WithEpisode(Episode("p1")).Build(),
            new DownloadQueueItemBuilder().WithEpisode(Episode("p2")).Build(),
            new DownloadQueueItemBuilder().WithEpisode(Episode("f1")).Failed("boom").Build(),
            new DownloadQueueItemBuilder().WithEpisode(Episode("x1")).Exhausted().Build(),
            new DownloadQueueItemBuilder().WithEpisode(Episode("c1")).Downloaded().Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        PipelineHealth health = await Handler(scope).Handle(new GetPipelineHealthQuery(), cancellationToken);

        // Assert
        health.Download.PendingCount.ShouldBe(2);
        health.Download.RetryingCount.ShouldBe(1);
        health.Download.ExhaustedCount.ShouldBe(1);
    }

    private static IRequestHandler<GetPipelineHealthQuery, PipelineHealth> Handler(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IRequestHandler<GetPipelineHealthQuery, PipelineHealth>>();
}
