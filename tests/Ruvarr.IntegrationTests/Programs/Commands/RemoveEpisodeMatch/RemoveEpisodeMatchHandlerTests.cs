using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.RemoveEpisodeMatch;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Programs.Commands.RemoveEpisodeMatch;

public sealed class RemoveEpisodeMatchHandlerTests(IntegrationTestFactory factory)
    : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private const string EpisodeRuvId = "EP0001";

    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task RemovesEveryLinkAndStoresTheEpisodeAsLeftUnmatched()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeAsync(cancellationToken);

        // Act
        RuvarrResult result = await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        RuvEpisode episode = await LoadEpisodeAsync(cancellationToken);
        episode.ShouldSatisfyAllConditions(
            () => episode.TvdbEpisodes.ShouldBeEmpty(),
            () => episode.MatchOrigin.ShouldBeNull(),
            () => episode.IsLeftUnmatched.ShouldBeTrue());
        (await CountLinksAsync(cancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task ReturnsEpisodeNotFound_ForAnUnknownEpisode()
    {
        // Act
        RuvarrResult result = await RemoveAsync("NONE01", TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(ProgramErrors.EpisodeNotFoundCode);
    }

    [Fact]
    public async Task SucceedsAgain_WhenTheMatchWasAlreadyRemoved()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeAsync(cancellationToken);
        await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Act
        RuvarrResult result = await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await LoadEpisodeAsync(cancellationToken)).IsLeftUnmatched.ShouldBeTrue();
    }

    public static TheoryData<string> DeletedStates => ["Pending", "PendingRepair", "Failed", "Exhausted"];

    [Theory]
    [MemberData(nameof(DeletedStates))]
    public async Task DeletesAWaitingOrFailedDownload(string state)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeAsync(cancellationToken, episode => state switch
        {
            "Pending" => new DownloadQueueItemBuilder().WithEpisode(episode).Build(),
            "PendingRepair" => new DownloadQueueItemBuilder().WithEpisode(episode).AsRepair().Build(),
            "Failed" => new DownloadQueueItemBuilder().WithEpisode(episode).Failed("network error").Build(),
            _ => new DownloadQueueItemBuilder().WithEpisode(episode).Exhausted().Build(),
        });

        // Act
        RuvarrResult result = await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StatusesAsync(cancellationToken)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(DownloadQueueStatus.Downloading)]
    [InlineData(DownloadQueueStatus.Complete)]
    public async Task KeepsARunningOrCompleteDownload(DownloadQueueStatus status)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeAsync(cancellationToken, episode =>
        {
            if (status is DownloadQueueStatus.Complete)
            {
                return new DownloadQueueItemBuilder().WithEpisode(episode).Downloaded().Build();
            }

            DownloadQueueItem item = DownloadQueueItem.Create(episode);
            item.MarkDownloading();
            return item;
        });

        // Act
        RuvarrResult result = await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StatusesAsync(cancellationToken)).ShouldBe([status]);
        (await LoadEpisodeAsync(cancellationToken)).IsLeftUnmatched.ShouldBeTrue();
    }

    [Fact]
    public async Task DeletesTheRecordedFilesOfAFailedDownload()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string fileName = null!;
        await ArrangeAsync(cancellationToken, episode =>
        {
            DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Failed("import failed").Build();
            fileName = item.FileName!;
            return item;
        });
        RuvarrSettings settings = factory.Services.GetRequiredService<ISettingsStore>().Current;
        Directory.CreateDirectory(settings.ResolvedEpisodeDownloadDirectory);
        string completedPath = Path.Join(settings.ResolvedEpisodeDownloadDirectory, fileName);
        await File.WriteAllTextAsync(completedPath, "episode", cancellationToken);

        // Act
        RuvarrResult result = await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(completedPath).ShouldBeFalse();
    }

    [Fact]
    public async Task RaisesDownloadDismissedEvent_ForADeletedDownload()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeAsync(cancellationToken, episode => new DownloadQueueItemBuilder().WithEpisode(episode).Build());
        IDomainEventBroadcaster broadcaster = factory.Services.GetRequiredService<IDomainEventBroadcaster>();
        using CancellationTokenSource subscriptionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        subscriptionCts.CancelAfter(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<DownloadDismissedEvent> events = broadcaster
            .Subscribe<DownloadDismissedEvent>(subscriptionCts.Token)
            .GetAsyncEnumerator(subscriptionCts.Token);
        ValueTask<bool> next = events.MoveNextAsync();

        // Act
        RuvarrResult result = await RemoveAsync(EpisodeRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await next).ShouldBeTrue();
        events.Current.Item.Episode.RuvId.ShouldBe(EpisodeRuvId);
        await events.DisposeAsync();
    }

    private async Task ArrangeAsync(CancellationToken cancellationToken, params Func<RuvEpisode, DownloadQueueItem>[] itemFactories)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(1, "RUV1", "Test Program", null, multipleEpisodes: true);
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode(EpisodeRuvId, new Uri("https://example.com/ep.mp4"), "Þáttur 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        RuvEpisode episode = program.Episodes[0];
        episode.MatchMultiple(
            [TvdbEpisode.Create(5001, 1, 1), TvdbEpisode.Create(5002, 1, 2)],
            SonarrStatuses.NotTracked,
            MatchOrigin.Automatic);
        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (Func<RuvEpisode, DownloadQueueItem> itemFactory in itemFactories)
        {
            dbContext.Set<DownloadQueueItem>().Add(itemFactory(episode));
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<RuvarrResult> RemoveAsync(string ruvId, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRequestHandler<RemoveEpisodeMatchCommand> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<RemoveEpisodeMatchCommand>>();
        return await handler.Handle(new RemoveEpisodeMatchCommand(ruvId), cancellationToken);
    }

    private async Task<RuvEpisode> LoadEpisodeAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<RuvEpisode>()
            .Include(x => x.Program)
            .Include(x => x.TvdbEpisodes)
            .SingleAsync(x => x.RuvId == EpisodeRuvId, cancellationToken);
    }

    private async Task<int> CountLinksAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<TvdbEpisode>().CountAsync(cancellationToken);
    }

    private async Task<List<DownloadQueueStatus>> StatusesAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().Select(x => x.Status).ToListAsync(cancellationToken);
    }
}
