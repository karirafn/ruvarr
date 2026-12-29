using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Dashboard;
using Ruvarr.Dashboard.Queries.GetNeedsAttention;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrWebhook;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Dashboard.Queries;

public sealed class GetNeedsAttentionHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task IsAllClear_WhenNothingNeedsAttention()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.IsAllClear.ShouldBeTrue();
    }

    [Fact]
    public async Task CountsUnmatchedEpisodesPerMonitoredProgram_SkippingOtherPrograms()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram missing = Series(3001, "Konráð og Baldur", monitored: true, hasMissing: true);
        missing.TryAddEpisode("a", new Uri("http://test.com"), "Jólin", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        missing.TryAddEpisode("b", new Uri("http://test.com"), "Vond lykt", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        missing.TryAddEpisode("generic", new Uri("http://test.com"), "Þáttur 3 af 10", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        missing.TryAddEpisode("matched", new Uri("http://test.com"), "Mótmæli", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        missing.Episodes.Single(e => e.RuvId == "matched").Match(401, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        RuvProgram notMissing = Series(3002, "All there", monitored: true, hasMissing: false);
        notMissing.TryAddEpisode("c", new Uri("http://test.com"), "Saga", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        RuvProgram notMonitored = Series(3003, "Not mine", monitored: false, hasMissing: true);
        notMonitored.TryAddEpisode("d", new Uri("http://test.com"), "Önnur saga", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        dbContext.AddRange(missing, notMissing, notMonitored);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.Items.ShouldBe([new UnmatchedEpisodesItem(3001, "Konráð og Baldur", 3, null)]);
    }

    [Fact]
    public async Task LeavesOutEpisodesWhoseMatchWasRemoved_AndProgramsWithOnlySuch()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram mixed = Series(3101, "Mixed", monitored: true, hasMissing: true);
        mixed.TryAddEpisode("open", new Uri("http://test.com"), "Jólin", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        mixed.TryAddEpisode("left1", new Uri("http://test.com"), "Vond lykt", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        mixed.Episodes.Single(e => e.RuvId == "left1").LeaveUnmatched();
        RuvProgram onlyLeft = Series(3102, "Only left", monitored: true, hasMissing: true);
        onlyLeft.TryAddEpisode("left2", new Uri("http://test.com"), "Saga", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20));
        onlyLeft.Episodes.Single(e => e.RuvId == "left2").LeaveUnmatched();
        dbContext.AddRange(mixed, onlyLeft);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.Items.ShouldBe([new UnmatchedEpisodesItem(3101, "Mixed", 1, null)]);
    }

    [Fact]
    public async Task OrdersUnmatchedProgramsByNearestExpiry_ThenCountThenName()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DateOnly today = DateOnly.FromDateTime(Now.UtcDateTime);

        RuvProgram undatedSmall = Series(3201, "Aaa", monitored: true, hasMissing: true);
        AddEpisodes(undatedSmall, ("u1", null));
        RuvProgram undatedBig = Series(3202, "Zzz", monitored: true, hasMissing: true);
        AddEpisodes(undatedBig, ("v1", null), ("v2", null));
        RuvProgram far = Series(3203, "Far", monitored: true, hasMissing: true);
        AddEpisodes(far, ("f1", today.AddDays(61)));
        RuvProgram near = Series(3204, "Near", monitored: true, hasMissing: true);
        AddEpisodes(near, ("n1", null), ("n2", today.AddDays(30)), ("n3", today.AddDays(5)));
        RuvProgram sameDateBig = Series(3205, "Same date big", monitored: true, hasMissing: true);
        AddEpisodes(sameDateBig, ("s1", today.AddDays(61)), ("s2", today.AddDays(70)));
        dbContext.AddRange(undatedSmall, undatedBig, far, near, sameDateBig);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.Items.ShouldBe(
        [
            new UnmatchedEpisodesItem(3204, "Near", 3, today.AddDays(5)),
            new UnmatchedEpisodesItem(3205, "Same date big", 2, today.AddDays(61)),
            new UnmatchedEpisodesItem(3203, "Far", 1, today.AddDays(61)),
            new UnmatchedEpisodesItem(3202, "Zzz", 2, null),
            new UnmatchedEpisodesItem(3201, "Aaa", 1, null),
        ]);
    }

    private static void AddEpisodes(RuvProgram program, params (string Id, DateOnly? Expires)[] episodes)
    {
        foreach ((string id, DateOnly? expires) in episodes)
        {
            program.TryAddEpisode(id, new Uri("http://test.com"), "Þáttur 1 af 10", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20), expires);
        }
    }

    [Fact]
    public async Task ListsExhaustedDownloadsBeforeRetryingOnes()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = Series(3101, "Kraftaflan", monitored: true, hasMissing: false);
        program.TryAddEpisode("retrying", new Uri("http://test.com"), "Kraftafmæli", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20), new DateOnly(2027, 1, 2));
        program.TryAddEpisode("exhausted", new Uri("http://test.com"), "Hernaðaraðgerð", "d", Now.UtcDateTime, TimeSpan.FromMinutes(20), new DateOnly(2027, 2, 3));
        program.Episodes.Single(e => e.RuvId == "exhausted").Match(501, 1, 16, SonarrStatuses.Missing(501), MatchOrigin.Automatic);
        dbContext.Add(program);
        dbContext.AddRange(
            new DownloadQueueItemBuilder().WithEpisode(program.Episodes.Single(e => e.RuvId == "retrying")).Failed("timeout").Build(),
            new DownloadQueueItemBuilder().WithEpisode(program.Episodes.Single(e => e.RuvId == "exhausted")).Exhausted().Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.Items.Count.ShouldBe(2);
        DownloadExhaustedItem exhausted = result.Items[0].ShouldBeOfType<DownloadExhaustedItem>();
        exhausted.EpisodeName.ShouldBe("Kraftaflan S01E16");
        exhausted.EpisodeRuvId.ShouldBe("exhausted");
        exhausted.ExpiryDate.ShouldBe(new DateOnly(2027, 2, 3));
        DownloadRetryingItem retrying = result.Items[1].ShouldBeOfType<DownloadRetryingItem>();
        retrying.EpisodeName.ShouldBe("Kraftaflan Kraftafmæli");
        retrying.NextRetryAtUtc.ShouldNotBeNull();
        retrying.ExpiryDate.ShouldBe(new DateOnly(2027, 1, 2));
    }

    [Fact]
    public async Task NamesEachFailingJobWithItsLastError()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        JobOutcomeNotifier outcomes = app.Services.GetRequiredService<JobOutcomeNotifier>();
        outcomes.RecordFailure("TvdbEpisodeLookupJob", "TVDB timed out");
        outcomes.RecordFailure("TvdbEpisodeLookupJob", "TVDB timed out");

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        JobFailingItem failing = result.Items.ShouldHaveSingleItem().ShouldBeOfType<JobFailingItem>();
        failing.Job.ShouldBe(PipelineJob.TvdbEpisodeLookup);
        failing.Failure.ConsecutiveFailures.ShouldBe(2);
        failing.Failure.LastError.ShouldBe("TVDB timed out");
    }

    [Fact]
    public async Task LabelsAFailedMovieDownloadWithItsTmdbTitleAndYear()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = new RuvProgramBuilder().WithRuvId(3201).WithName("Riða").WithMovieCandidate().Build();
        program.TryAddEpisode("movie", new Uri("http://test.com"), "Riða", "d", Now.UtcDateTime, TimeSpan.FromMinutes(90));
        program.MatchTmdb(new TmdbMovieBuilder().WithId(9301).WithName("Rift").WithYear(2024).Build());
        dbContext.Add(program);
        dbContext.Add(new DownloadQueueItemBuilder().WithEpisode(program.Episodes.Single()).Exhausted().Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        DownloadExhaustedItem item = result.Items.ShouldHaveSingleItem().ShouldBeOfType<DownloadExhaustedItem>();
        item.EpisodeName.ShouldBe("Rift (2024)");
        item.EpisodeRuvId.ShouldBe("movie");
    }

    [Fact]
    public async Task DoesNotListAnUnmatchedMovieCandidate()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram candidate = new RuvProgramBuilder().WithRuvId(3301).WithName("Aleinn heima").WithMovieCandidate().Build();
        candidate.TryAddEpisode("m", new Uri("http://test.com"), "Aleinn heima", "d", Now.UtcDateTime, TimeSpan.FromMinutes(90));
        candidate.SetMonitoredStatus(true);
        candidate.SetHasMissingEpisodes(true);
        dbContext.Add(candidate);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.IsAllClear.ShouldBeTrue();
    }

    [Fact]
    public async Task ListsRadarrWebhookAndFolderCheckProblems_OnlyWhileRadarrIsConfigured()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        app.Services.GetRequiredService<RadarrWebhookHealth>().Record(RadarrWebhookReconcileOutcome.RadarrUnreachable(Now));
        app.Services.GetRequiredService<RadarrFolderCheckHealth>().Record(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Failing, "/data/movies", Now));
        ISettingsStore store = app.Services.GetRequiredService<ISettingsStore>();

        // Act
        NeedsAttentionList unconfigured = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);
        await store.SaveAsync(store.Current with { RadarrBaseAddress = "http://radarr:7878", RadarrApiKey = "key" }, cancellationToken);
        NeedsAttentionList configured = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        unconfigured.IsAllClear.ShouldBeTrue();
        configured.Items.Select(i => i.GetType()).ShouldBe([typeof(RadarrWebhookFailingItem), typeof(RadarrFolderCheckFailingItem)]);
    }

    [Fact]
    public async Task NamesTheTmdbMovieLookupJob_WhenItFails()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = factory.At(Now);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        app.Services.GetRequiredService<JobOutcomeNotifier>().RecordFailure("TmdbMovieLookupJob", "TMDB timed out");

        // Act
        NeedsAttentionList result = await Handler(scope).Handle(new GetNeedsAttentionQuery(), cancellationToken);

        // Assert
        result.Items.ShouldHaveSingleItem().ShouldBeOfType<JobFailingItem>().Job.ShouldBe(PipelineJob.TmdbMovieLookup);
    }

    private static RuvProgram Series(int ruvId, string name, bool monitored, bool hasMissing)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(ruvId + 7000).Build());
        program.SetMonitoredStatus(monitored);
        program.SetHasMissingEpisodes(hasMissing);
        return program;
    }

    private static IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList> Handler(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList>>();
}
