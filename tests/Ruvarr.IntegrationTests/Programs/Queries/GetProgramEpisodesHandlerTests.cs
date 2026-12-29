using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Programs.Queries;

public sealed class GetProgramEpisodesHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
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
    public async Task ReturnsEpisodesInOrder()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30002, "RÚV1", "Ordered Episodes Program", null, multipleEpisodes: true);
        program.MatchTvdb(TvdbSeries.Create(8001, "Ordered Series"));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("OE-EP2", new Uri("https://example.com/ep2.mp4"), "Episode 2", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("OE-EP1", new Uri("https://example.com/ep1.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        program.Episodes[0].Match(tvdbId: 7002, season: 1, episode: 2, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        program.Episodes[1].Match(tvdbId: 7001, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30002), cancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result[0].TvdbMatches[0].EpisodeNumber.ShouldBe(1);
        result[1].TvdbMatches[0].EpisodeNumber.ShouldBe(2);
    }

    [Fact]
    public async Task ReturnsEmptyList()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30003, "RÚV1", "No Episodes Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30003), cancellationToken);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReturnsRuvUrlWhenSlugPresent()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30004, "RÚV1", "Slug Program", null, multipleEpisodes: true, slug: "frettir");
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("ab1234", new Uri("https://example.com/ep.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30004), cancellationToken);

        // Assert
        result.Count.ShouldBe(1);
        result[0].RuvUrl.ShouldBe(new Uri("https://www.ruv.is/sjonvarp/spila/frettir/30004/ab1234"));
    }

    [Fact]
    public async Task ReturnsExpiryDate()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30007, "RÚV1", "Expiry Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("EX-1", new Uri("https://example.com/ep1.mp4"), "Dated", "Desc", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30), new DateOnly(2027, 8, 16));
        program.TryAddEpisode("EX-2", new Uri("https://example.com/ep2.mp4"), "Undated", "Desc", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30007), cancellationToken);

        // Assert
        result.Single(e => e.EpisodeRuvId == "EX-1").ExpiryDate.ShouldBe(new DateOnly(2027, 8, 16));
        result.Single(e => e.EpisodeRuvId == "EX-2").ExpiryDate.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsWhetherTheEpisodeWasLeftUnmatched()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30019, "RÚV1", "Left Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("LU-1", new Uri("https://example.com/ep1.mp4"), "Left", "Desc", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30));
        program.TryAddEpisode("LU-2", new Uri("https://example.com/ep2.mp4"), "Open", "Desc", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30));
        program.Episodes.Single(e => e.RuvId == "LU-1").LeaveUnmatched();
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30019), cancellationToken);

        // Assert
        result.Single(e => e.EpisodeRuvId == "LU-1").IsLeftUnmatched.ShouldBeTrue();
        result.Single(e => e.EpisodeRuvId == "LU-2").IsLeftUnmatched.ShouldBeFalse();
    }

    [Fact]
    public async Task ReturnsTheRuvEpisodeNumberFromTheTitle()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30011, "RÚV1", "Numbered Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("NUM-1", new Uri("https://example.com/n1.mp4"), "Þáttur 4 af 30", "Desc", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30));
        program.TryAddEpisode("NUM-2", new Uri("https://example.com/n2.mp4"), "RIFF", "Desc", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30011), cancellationToken);

        // Assert
        result.Single(e => e.EpisodeRuvId == "NUM-1").RuvEpisodeNumber.ShouldBe(4);
        result.Single(e => e.EpisodeRuvId == "NUM-2").RuvEpisodeNumber.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsDuration()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30006, "RÚV1", "Duration Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("DUR-EP1", new Uri("https://example.com/ep.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("DUR-EP2", new Uri("https://example.com/ep2.mp4"), "Episode 2", "Desc", DateTime.UtcNow, TimeSpan.Zero);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30006), cancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result.Single(x => x.EpisodeRuvId == "DUR-EP1").Duration.ShouldBe(TimeSpan.FromMinutes(30));
        result.Single(x => x.EpisodeRuvId == "DUR-EP2").Duration.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task ReturnsTvdbUrlForMatchedEpisodes()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30007, "RÚV1", "TVDB URL Program", null, multipleEpisodes: true);
        program.MatchTvdb(TvdbSeries.Create(9001, "TVDB URL Series", slug: "tvdb-url-series"));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("TVDB-EP1", new Uri("https://example.com/ep.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("TVDB-EP2", new Uri("https://example.com/ep2.mp4"), "Episode 2", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        program.Episodes[0].Match(tvdbId: 5001, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30007), cancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        EpisodeSummary matched = result.Single(x => x.EpisodeRuvId == "TVDB-EP1");
        matched.TvdbMatches[0].TvdbUrl.ShouldBe(new Uri("https://www.thetvdb.com/series/tvdb-url-series/episodes/5001"));

        EpisodeSummary unmatched = result.Single(x => x.EpisodeRuvId == "TVDB-EP2");
        unmatched.TvdbMatches.ShouldBeEmpty();
    }

    [Fact]
    public async Task OrdersUnmatchedEpisodesByFirstRun()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30008, "RÚV1", "Unmatched Order Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        DateTime thirdRun = new(2025, 3, 3, 12, 0, 0, DateTimeKind.Utc);
        DateTime firstRun = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        DateTime secondRun = new(2025, 2, 2, 12, 0, 0, DateTimeKind.Utc);

        program.TryAddEpisode("UM-EP3", new Uri("https://example.com/ep3.mp4"), "Episode 3", "Desc", thirdRun, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("UM-EP1", new Uri("https://example.com/ep1.mp4"), "Episode 1", "Desc", firstRun, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("UM-EP2", new Uri("https://example.com/ep2.mp4"), "Episode 2", "Desc", secondRun, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30008), cancellationToken);

        // Assert
        result.Count.ShouldBe(3);
        result[0].EpisodeRuvId.ShouldBe("UM-EP1");
        result[1].EpisodeRuvId.ShouldBe("UM-EP2");
        result[2].EpisodeRuvId.ShouldBe("UM-EP3");
    }

    [Fact]
    public async Task ReturnsNullRuvUrlWhenSlugAbsent()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30005, "RÚV1", "No Slug Program", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("cd5678", new Uri("https://example.com/ep.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30005), cancellationToken);

        // Assert
        result.Count.ShouldBe(1);
        result[0].RuvUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ProjectsPerLinkAndCombinedSonarrStatus()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30009, "RÚV1", "Sonarr Status Program", null, multipleEpisodes: true);
        program.MatchTvdb(TvdbSeries.Create(9101, "Sonarr Status Series"));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("SS-EP1", new Uri("https://example.com/ep1.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("SS-EP2", new Uri("https://example.com/ep2.mp4"), "Episode 2", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        program.Episodes.Single(e => e.RuvId == "SS-EP1").MatchMultiple(
            [TvdbEpisode.Create(9201, 1, 1), TvdbEpisode.Create(9202, 1, 2)],
            SonarrEpisodeStatuses.From(new Dictionary<int, SonarrEpisodeStatus>
            {
                [9201] = SonarrEpisodeStatus.Downloaded,
                [9202] = SonarrEpisodeStatus.Missing,
            }),
            MatchOrigin.Manual);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30009), cancellationToken);

        // Assert
        EpisodeSummary matched = result.Single(x => x.EpisodeRuvId == "SS-EP1");
        matched.TvdbMatches.Select(m => m.SonarrStatus).ShouldBe([SonarrEpisodeStatus.Downloaded, SonarrEpisodeStatus.Missing]);
        matched.SonarrStatus.ShouldBe(SonarrEpisodeStatus.Missing);
        result.Single(x => x.EpisodeRuvId == "SS-EP2").SonarrStatus.ShouldBeNull();
    }

    [Fact]
    public async Task SetsTheLibraryStatus_FromTheEpisodesDownloadItemsAndCombinedSonarrStatus()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

        RuvProgram program = RuvProgram.Create(30010, "RÚV1", "Library Status Program", null, multipleEpisodes: true);
        program.MatchTvdb(TvdbSeries.Create(9301, "Library Status Series"));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);
        foreach (string id in new[] { "LS-DOWNLOADED", "LS-UNMATCHED-ITEM", "LS-UNMATCHED" })
        {
            program.TryAddEpisode(id, new Uri($"https://example.com/{id}.mp4"), id, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        program.Episodes.Single(e => e.RuvId == "LS-DOWNLOADED").MatchMultiple(
            [TvdbEpisode.Create(9401, 1, 1)],
            SonarrEpisodeStatuses.From(new Dictionary<int, SonarrEpisodeStatus> { [9401] = SonarrEpisodeStatus.Downloaded }),
            MatchOrigin.Manual);
        dbContext.Add(new DownloadQueueItemBuilder().WithEpisode(program.Episodes.Single(e => e.RuvId == "LS-UNMATCHED-ITEM")).Build());
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        List<EpisodeSummary> result = await handler.Handle(new GetProgramEpisodesQuery(30010), cancellationToken);

        // Assert
        result.Single(x => x.EpisodeRuvId == "LS-DOWNLOADED").LibraryStatus!.Status.ShouldBe(LibraryStatus.InLibrary);
        result.Single(x => x.EpisodeRuvId == "LS-UNMATCHED-ITEM").LibraryStatus!.Status.ShouldBe(LibraryStatus.Pending);
        result.Single(x => x.EpisodeRuvId == "LS-UNMATCHED").LibraryStatus.ShouldBeNull();
    }
}
