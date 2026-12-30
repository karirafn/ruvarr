using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Downloads;

public sealed class MovieMissingEventHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private static readonly DateTime FirstBroadcast = new(2022, 12, 24, 21, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ReBroadcast = new(2025, 12, 24, 21, 0, 0, DateTimeKind.Utc);

    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static RuvProgram AddMatchedProgram(RuvarrDbContext dbContext, TmdbMovie movie, int ruvId, DateTime firstRun, string name = "Aleinn heima")
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithMovieCandidate().Build();
        program.TryAddEpisode($"{ruvId}-1", new Uri($"https://example.com/{ruvId}.m3u8"), "Aleinn heima", "", firstRun, TimeSpan.FromMinutes(98));
        program.MatchTmdb(movie);
        dbContext.Set<RuvProgram>().Add(program);
        return program;
    }

    private async Task<List<DownloadQueueItem>> StoredItemsAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().Include(x => x.Episode).ToListAsync(cancellationToken);
    }

    [Fact]
    public async Task TwoProgramsSharingOneMovie_QueueOneItemForTheNewestBroadcast()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(771).Build();
        AddMatchedProgram(dbContext, movie, 100, FirstBroadcast);
        AddMatchedProgram(dbContext, movie, 200, ReBroadcast);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        DownloadQueueItem item = (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem();
        item.Episode.RuvId.ShouldBe("200-1");
    }

    [Fact]
    public async Task NewerEnglishSubtitledVersion_QueuesTheNewestPlainBroadcast()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(775).Build();
        AddMatchedProgram(dbContext, movie, 600, FirstBroadcast);
        AddMatchedProgram(dbContext, movie, 700, ReBroadcast);
        AddMatchedProgram(dbContext, movie, 800, ReBroadcast.AddDays(1), "Aleinn heima (with English subtitles)");
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem().Episode.RuvId.ShouldBe("700-1");
    }

    [Fact]
    public async Task OnlyAnEnglishSubtitledVersion_QueuesIt()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(776).Build();
        AddMatchedProgram(dbContext, movie, 900, FirstBroadcast, "Aleinn heima (with English subtitles)");
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem().Episode.RuvId.ShouldBe("900-1");
    }

    [Theory]
    [InlineData(DownloadQueueStatus.Pending)]
    [InlineData(DownloadQueueStatus.Failed)]
    public async Task UnfinishedItemOnAnyProgramOfTheMovie_QueuesNothing(DownloadQueueStatus status)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(772).Build();
        RuvProgram older = AddMatchedProgram(dbContext, movie, 300, FirstBroadcast);
        AddMatchedProgram(dbContext, movie, 400, ReBroadcast);
        DownloadQueueItemBuilder existing = new DownloadQueueItemBuilder().WithEpisode(older.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(
            (status == DownloadQueueStatus.Failed ? existing.Failed("FFmpeg download failed") : existing).Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem().Status.ShouldBe(status);
    }

    [Fact]
    public async Task OnlyCompleteItemsExist_QueuesTheNewestBroadcast()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(773).Build();
        RuvProgram older = AddMatchedProgram(dbContext, movie, 500, FirstBroadcast);
        dbContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(older.Episodes[0]).Downloaded().Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).Count(x => x.Status == DownloadQueueStatus.Pending).ShouldBe(1);
    }

    [Fact]
    public async Task MovieWithoutEpisodes_QueuesNothing()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(774).Build();
        dbContext.Set<TmdbMovie>().Add(movie);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldBeEmpty();
    }
}