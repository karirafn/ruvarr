using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Dashboard.Queries.GetShowsFeed;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Dashboard.Queries;

public sealed class GetShowsFeedHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task ReturnsEmptyFeeds_WhenNothingWasCreatedThisWeek()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();

        // Act
        ShowsFeed feed = await Handler(scope).Handle(new GetShowsFeedQuery(), cancellationToken);

        // Assert
        feed.YourShows.ShouldBeEmpty();
        feed.NewOnRuv.ShouldBeEmpty();
        feed.Today.ShouldBe(DateOnly.FromDateTime(Now.LocalDateTime));
    }

    [Fact]
    public async Task GroupsMonitoredEpisodesByLocalDayNewestFirst_AndSkipsUnmonitoredAndOlderEpisodes()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram monitored = MonitoredSeries(2001, "Kraftaflan");
        monitored.TryAddEpisode("today", new Uri("http://test.com"), "Today ep", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        monitored.TryAddEpisode("twodays", new Uri("http://test.com"), "Older ep", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        monitored.TryAddEpisode("stale", new Uri("http://test.com"), "Stale ep", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        RuvProgram unmonitored = new RuvProgramBuilder().WithRuvId(2002).WithName("Not mine").WithMultipleEpisodes().Build();
        unmonitored.TryAddEpisode("other", new Uri("http://test.com"), "Other ep", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        dbContext.AddRange(monitored, unmonitored);
        await dbContext.SaveChangesAsync(cancellationToken);
        await dbContext.BackdateEpisodeAsync("today", Now.UtcDateTime.AddMinutes(-1), cancellationToken);
        await dbContext.BackdateEpisodeAsync("twodays", Now.UtcDateTime.AddDays(-2), cancellationToken);
        await dbContext.BackdateEpisodeAsync("stale", Now.UtcDateTime.AddDays(-8), cancellationToken);

        // Act
        ShowsFeed feed = await Handler(scope).Handle(new GetShowsFeedQuery(), cancellationToken);

        // Assert
        feed.YourShows.Select(d => d.Date).ShouldBe([
            DateOnly.FromDateTime(Now.AddMinutes(-1).LocalDateTime),
            DateOnly.FromDateTime(Now.AddDays(-2).LocalDateTime),
        ]);
        feed.YourShows.SelectMany(d => d.Programs).Select(p => p.Name).Distinct().ShouldBe(["Kraftaflan"]);
        feed.YourShows[0].Programs.Single().Episodes.Select(e => e.Title).ShouldBe(["Today ep"]);
        feed.YourShows[1].Programs.Single().Episodes.Select(e => e.Title).ShouldBe(["Older ep"]);
    }

    [Fact]
    public async Task ReportsEachEpisodesProgressFromItsMatchDownloadAndSonarrStatus()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = MonitoredSeries(2101, "Blæja");
        AddEpisode(program, "unmatched");
        RuvEpisode inSonarr = AddEpisode(program, "in-sonarr");
        inSonarr.Match(301, 1, 1, SonarrStatuses.Of(301, SonarrEpisodeStatus.Downloaded), MatchOrigin.Automatic);
        RuvEpisode waiting = AddEpisode(program, "waiting");
        waiting.Match(302, 1, 2, SonarrStatuses.Missing(302), MatchOrigin.Automatic);
        RuvEpisode viaRuvarr = AddEpisode(program, "via-ruvarr");
        viaRuvarr.Match(303, 1, 3, SonarrStatuses.Of(303, SonarrEpisodeStatus.Downloaded), MatchOrigin.Automatic);
        RuvEpisode failed = AddEpisode(program, "failed");
        failed.Match(304, 1, 4, SonarrStatuses.Missing(304), MatchOrigin.Automatic);
        RuvEpisode downloading = AddEpisode(program, "downloading");
        downloading.MatchMultiple([TvdbEpisode.Create(305, 1, 5), TvdbEpisode.Create(306, 1, 6)], SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        dbContext.Add(program);
        DownloadQueueItem inProgress = DownloadQueueItem.Create(downloading);
        inProgress.MarkDownloading();
        dbContext.AddRange(
            new DownloadQueueItemBuilder().WithEpisode(viaRuvarr).Downloaded().Build(),
            new DownloadQueueItemBuilder().WithEpisode(failed).Exhausted().Build(),
            inProgress);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ShowsFeed feed = await Handler(scope).Handle(new GetShowsFeedQuery(), cancellationToken);

        // Assert
        Dictionary<string, FeedEpisode> episodes = feed.YourShows.Single().Programs.Single().Episodes.ToDictionary(e => e.RuvId);
        episodes["unmatched"].Progress.ShouldBe(EpisodeProgress.NotMatched);
        episodes["unmatched"].SeasonEpisodeLabel.ShouldBeNull();
        episodes["in-sonarr"].Progress.ShouldBe(EpisodeProgress.AlreadyInSonarr);
        episodes["waiting"].Progress.ShouldBe(EpisodeProgress.WaitingForSonarr);
        episodes["via-ruvarr"].Progress.ShouldBe(EpisodeProgress.ViaRuvarr);
        episodes["failed"].Progress.ShouldBe(EpisodeProgress.DownloadFailed);
        episodes["downloading"].Progress.ShouldBe(EpisodeProgress.Downloading);
        episodes["downloading"].SeasonEpisodeLabel.ShouldBe("S01E05–06");
    }

    [Fact]
    public async Task ListsProgramsCreatedThisWeekNewestFirst_WithTheActionEachMatchStateAllows()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram unmatched = new RuvProgramBuilder().WithRuvId(2201).WithName("Unmatched").Build();
        RuvProgram series = new RuvProgramBuilder().WithRuvId(2202).WithName("Series").WithMultipleEpisodes().Build();
        series.MatchTvdb(new TvdbSeriesBuilder().WithId(9202).Build());
        RuvProgram monitored = MonitoredSeries(2203, "Monitored");
        RuvProgram movie = new RuvProgramBuilder().WithRuvId(2204).WithName("Movie").Build();
        movie.MatchTmdb(new TmdbMovieBuilder().WithId(9204).Build());
        RuvProgram old = new RuvProgramBuilder().WithRuvId(2205).WithName("Old").Build();
        dbContext.AddRange(unmatched, series, monitored, movie, old);
        await dbContext.SaveChangesAsync(cancellationToken);
        await dbContext.BackdateProgramAsync(2201, Now.UtcDateTime.AddHours(-1), cancellationToken);
        await dbContext.BackdateProgramAsync(2202, Now.UtcDateTime.AddHours(-2), cancellationToken);
        await dbContext.BackdateProgramAsync(2203, Now.UtcDateTime.AddHours(-3), cancellationToken);
        await dbContext.BackdateProgramAsync(2204, Now.UtcDateTime.AddHours(-4), cancellationToken);
        await dbContext.BackdateProgramAsync(2205, Now.UtcDateTime.AddDays(-8), cancellationToken);

        // Act
        ShowsFeed feed = await Handler(scope).Handle(new GetShowsFeedQuery(), cancellationToken);

        // Assert
        feed.NewOnRuv.Select(p => (p.Name, p.Action, p.Kind)).ShouldBe([
            ("Unmatched", NewProgramAction.Match, NewProgramKind.OneOff),
            ("Series", NewProgramAction.AddToSonarr, NewProgramKind.Series),
            ("Monitored", NewProgramAction.None, NewProgramKind.Series),
            ("Movie", NewProgramAction.None, NewProgramKind.Movie),
        ]);
    }

    private static RuvProgram MonitoredSeries(int ruvId, string name)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(ruvId + 7000).Build());
        program.SetMonitoredStatus(true);
        return program;
    }

    private static RuvEpisode AddEpisode(RuvProgram program, string ruvId)
    {
        program.TryAddEpisode(ruvId, new Uri("http://test.com"), $"Title {ruvId}", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        return program.Episodes.Single(e => e.RuvId == ruvId);
    }

    private static IRequestHandler<GetShowsFeedQuery, ShowsFeed> Handler(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
}
