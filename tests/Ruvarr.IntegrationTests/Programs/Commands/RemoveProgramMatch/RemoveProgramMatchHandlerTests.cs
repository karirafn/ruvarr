using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.RemoveProgramMatch;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Programs.Commands.RemoveProgramMatch;

public sealed class RemoveProgramMatchHandlerTests(IntegrationTestFactory factory)
    : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private const int ProgramRuvId = 1;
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
    public async Task RemovesTheSeriesMatchAndEverythingThatDependsOnIt()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeSeriesAsync(cancellationToken);

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        RuvProgram program = await LoadProgramAsync(cancellationToken);
        program.ShouldSatisfyAllConditions(
            () => program.Series.ShouldBeNull(),
            () => program.Movie.ShouldBeNull(),
            () => program.ManualSeasons.ShouldBeNull(),
            () => program.IsMonitored.ShouldBeFalse(),
            () => program.HasMissingEpisodes.ShouldBeFalse(),
            () => program.IsLeftUnmatched.ShouldBeTrue(),
            () => program.Episodes.ShouldAllBe(x => x.TvdbEpisodes.Count == 0));
        (await CountLinksAsync(cancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task RemovesTheMovieMatch()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeMovieAsync(cancellationToken);

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        RuvProgram program = await LoadProgramAsync(cancellationToken);
        program.Movie.ShouldBeNull();
        program.IsLeftUnmatched.ShouldBeTrue();
    }

    [Fact]
    public async Task ReturnsProgramNotFound_ForAnUnknownProgram()
    {
        // Act
        RuvarrResult result = await RemoveAsync(999, TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(ProgramErrors.ProgramNotFoundCode);
    }

    [Fact]
    public async Task ChangesNothing_WhileADownloadIsRunning()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeSeriesAsync(
            cancellationToken,
            episode => new DownloadQueueItemBuilder().WithEpisode(episode).Failed("network error").Build(),
            episode =>
            {
                DownloadQueueItem item = DownloadQueueItem.Create(episode);
                item.MarkDownloading();
                return item;
            });

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Description.ShouldBe("A download of this program is running. Try again when it has finished.");
        RuvProgram program = await LoadProgramAsync(cancellationToken);
        program.Series.ShouldNotBeNull();
        program.IsLeftUnmatched.ShouldBeFalse();
        (await StatusesAsync(cancellationToken)).Order().ShouldBe([DownloadQueueStatus.Downloading, DownloadQueueStatus.Failed]);
    }

    public static TheoryData<string> DeletedStates => ["Pending", "PendingRepair", "Failed", "Exhausted"];

    [Theory]
    [MemberData(nameof(DeletedStates))]
    public async Task DeletesAWaitingOrFailedDownload(string state)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeSeriesAsync(cancellationToken, episode => state switch
        {
            "Pending" => new DownloadQueueItemBuilder().WithEpisode(episode).Build(),
            "PendingRepair" => new DownloadQueueItemBuilder().WithEpisode(episode).AsRepair().Build(),
            "Failed" => new DownloadQueueItemBuilder().WithEpisode(episode).Failed("network error").Build(),
            _ => new DownloadQueueItemBuilder().WithEpisode(episode).Exhausted().Build(),
        });

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StatusesAsync(cancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsACompleteDownload()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeSeriesAsync(cancellationToken, episode => new DownloadQueueItemBuilder().WithEpisode(episode).Downloaded().Build());

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StatusesAsync(cancellationToken)).ShouldBe([DownloadQueueStatus.Complete]);
    }

    [Fact]
    public async Task DeletesTheRecordedFilesOfAFailedEpisodeDownload()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string fileName = null!;
        await ArrangeSeriesAsync(cancellationToken, episode =>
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
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(completedPath).ShouldBeFalse();
    }

    [Fact]
    public async Task DeletesTheRecordedFilesOfAFailedMovieDownloadFromTheMovieDirectory()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string fileName = null!;
        await ArrangeMovieAsync(cancellationToken, episode =>
        {
            DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Failed("import failed").Build();
            fileName = item.FileName!;
            return item;
        });
        RuvarrSettings settings = factory.Services.GetRequiredService<ISettingsStore>().Current;
        Directory.CreateDirectory(settings.ResolvedMovieDownloadDirectory);
        string completedPath = Path.Join(settings.ResolvedMovieDownloadDirectory, fileName);
        await File.WriteAllTextAsync(completedPath, "movie", cancellationToken);

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(completedPath).ShouldBeFalse();
    }

    [Fact]
    public async Task RaisesProgramUnmatchedEvent()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ArrangeSeriesAsync(cancellationToken);
        IDomainEventBroadcaster broadcaster = factory.Services.GetRequiredService<IDomainEventBroadcaster>();
        using CancellationTokenSource subscriptionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        subscriptionCts.CancelAfter(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<ProgramUnmatchedEvent> events = broadcaster
            .Subscribe<ProgramUnmatchedEvent>(subscriptionCts.Token)
            .GetAsyncEnumerator(subscriptionCts.Token);
        ValueTask<bool> next = events.MoveNextAsync();

        // Act
        RuvarrResult result = await RemoveAsync(ProgramRuvId, cancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await next).ShouldBeTrue();
        events.Current.RuvId.ShouldBe(ProgramRuvId);
        await events.DisposeAsync();
    }

    private async Task ArrangeSeriesAsync(CancellationToken cancellationToken, params Func<RuvEpisode, DownloadQueueItem>[] itemFactories)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(ProgramRuvId, "RUV1", "Test Program", null, multipleEpisodes: true);
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());
        program.SetManualSeasons([1], [1]);
        program.SetMonitoredStatus(true);
        program.SetHasMissingEpisodes(true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode(EpisodeRuvId, new Uri("https://example.com/ep.mp4"), "Þáttur 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("EP0002", new Uri("https://example.com/ep2.mp4"), "Þáttur 2", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.Episodes[0].Match(5001, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Manual);
        program.Episodes[1].Match(5002, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        await dbContext.SaveChangesAsync(cancellationToken);

        await AddItemsAsync(dbContext, program.Episodes, itemFactories, cancellationToken);
    }

    private async Task ArrangeMovieAsync(CancellationToken cancellationToken, params Func<RuvEpisode, DownloadQueueItem>[] itemFactories)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(ProgramRuvId, "RUV1", "Home Alone", null, multipleEpisodes: false, movieCandidate: true);
        program.MatchTmdb(new TmdbMovieBuilder().WithId(771).WithName("Home Alone").WithYear(1990).Build());
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode(EpisodeRuvId, new Uri("https://example.com/ep.mp4"), null, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(100));
        await dbContext.SaveChangesAsync(cancellationToken);

        await AddItemsAsync(dbContext, program.Episodes, itemFactories, cancellationToken);
    }

    private static async Task AddItemsAsync(
        RuvarrDbContext dbContext,
        IReadOnlyList<RuvEpisode> episodes,
        Func<RuvEpisode, DownloadQueueItem>[] itemFactories,
        CancellationToken cancellationToken)
    {
        // One unfinished download per episode is allowed, so each item goes to the next episode.
        for (int i = 0; i < itemFactories.Length; i++)
        {
            dbContext.Set<DownloadQueueItem>().Add(itemFactories[i](episodes[i % episodes.Count]));
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<RuvarrResult> RemoveAsync(int ruvId, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRequestHandler<RemoveProgramMatchCommand> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<RemoveProgramMatchCommand>>();
        return await handler.Handle(new RemoveProgramMatchCommand(ruvId), cancellationToken);
    }

    private async Task<RuvProgram> LoadProgramAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<RuvProgram>()
            .Include(x => x.Episodes)
            .ThenInclude(x => x.TvdbEpisodes)
            .SingleAsync(x => x.RuvId == ProgramRuvId, cancellationToken);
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
