using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Programs.Queries.GetProgram;

using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Programs.Queries;

public sealed class GetProgramHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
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
    public async Task ReturnsCorrectShape()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40001)
            .WithChannel("RÚV1")
            .WithName("Detail Test Program")
            .WithMultipleEpisodes()
            .Build();
        program.MatchTvdb(new TvdbSeriesBuilder()
            .WithName("Detail Series")
            .WithSlug("detail-series")
            .Build());
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40001), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.ProgramRuvId.ShouldBe(40001);
        result.ProgramName.ShouldBe("Detail Test Program");
        result.Channel.ShouldBe("RÚV1");
        result.SeriesName.ShouldBe("Detail Series");
        result.TvdbUrl.ShouldBe(new Uri("https://www.thetvdb.com/series/detail-series"));
        result.EpisodeCount.ShouldBe(0);
    }

    [Fact]
    public async Task CarriesTheLeftUnmatchedFlag()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder().WithRuvId(40002).WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().Build());
        program.LeaveUnmatched();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40002), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.IsLeftUnmatched.ShouldBeTrue();
        result.SeriesName.ShouldBeNull();
    }

    [Theory]
    [InlineData(new[] { "Þáttur 1 af 30", "Þáttur 2 af 30", "RIFF" }, 30)]
    [InlineData(new[] { "Þáttur 1 af 30", "Þáttur 2 af 26" }, null)]
    [InlineData(new string[0], null)]
    public async Task ReturnsTheStatedSeasonLengthFromTheEpisodeTitles(string[] titles, int? expected)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder().WithRuvId(40020).WithMultipleEpisodes().Build();
        for (int i = 0; i < titles.Length; i++)
        {
            program.TryAddEpisode($"SL-{i}", new Uri($"https://example.com/sl{i}.mp4"), titles[i], "d", new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(7));
        }
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40020), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.StatedSeasonLength.ShouldBe(expected);
    }

    [Fact]
    public async Task ReturnsRuvUrlWhenProgramHasSlug()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40010)
            .WithSlug("detail-slug")
            .WithMultipleEpisodes()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40010), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.RuvUrl.ShouldBe(new Uri("https://www.ruv.is/sjonvarp/spila/detail-slug/40010"));
    }

    [Fact]
    public async Task ReturnsRuvUrlAsNullWhenProgramHasNoSlug()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40011)
            .WithMultipleEpisodes()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40011), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.RuvUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsImageUrlWhenProgramHasImageUrl()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40020)
            .WithMultipleEpisodes()
            .WithImageUrl(new Uri("https://example.com/hero.jpg"))
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40020), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.ImageUrl.ShouldBe(new Uri("https://example.com/hero.jpg"));
    }

    [Fact]
    public async Task ReturnsImageUrlAsNullWhenProgramHasNoImageUrl()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40021)
            .WithMultipleEpisodes()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40021), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.ImageUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsDescriptionWhenProgramHasDescription()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40030)
            .WithMultipleEpisodes()
            .WithDescription("First paragraph.\n\nSecond paragraph.")
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40030), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.Description.ShouldBe("First paragraph.\n\nSecond paragraph.");
    }

    [Fact]
    public async Task ReturnsDescriptionAsNullWhenProgramHasNoDescription()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40031)
            .WithMultipleEpisodes()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40031), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.Description.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsEpisodeCount()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40040)
            .WithMultipleEpisodes()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        program.TryAddEpisode("EP1", new Uri("https://example.com/ep1.mp4"), "Episode 1", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("EP2", new Uri("https://example.com/ep2.mp4"), "Episode 2", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40040), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.EpisodeCount.ShouldBe(2);
    }

    [Fact]
    public async Task ReturnsNullForUnknownRuvId()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(99999), cancellationToken);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsManualSeasonsAndTheSeasonParsedFromTheName()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40020)
            .WithName("Bursti II")
            .WithMultipleEpisodes()
            .Build();
        program.MatchTvdb(new TvdbSeriesBuilder().Build());
        program.SetManualSeasons([3, 1], [1, 2, 3]).IsSuccess.ShouldBeTrue();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40020), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.ManualSeasons.ShouldBe([1, 3]);
        result.ParsedSeasonToken.ShouldBe("II");
        result.ParsedSeasonNumber.ShouldBe(2);
    }

    [Fact]
    public async Task ReturnsNoManualSeasonsWhenAutomatic()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40021)
            .WithName("Hundurinn Ibbi")
            .WithForeignName(null)
            .WithMultipleEpisodes()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40021), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.ManualSeasons.ShouldBeEmpty();
        result.ParsedSeasonToken.ShouldBeNull();
        result.ParsedSeasonNumber.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsTheMovieCandidateFlagForeignNameAndRuntimeOfTheLatestEpisode()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40100)
            .WithName("Skógarlíf")
            .WithForeignName("The Jungle Book")
            .WithMovieCandidate()
            .Build();
        program.TryAddEpisode("ep-old", new Uri("https://example.test/old"), "Skógarlíf", "Description", new DateTime(2024, 12, 20, 20, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(70));
        program.TryAddEpisode("ep-new", new Uri("https://example.test/new"), "Skógarlíf", "Description", new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc), TimeSpan.FromSeconds(74.6 * 60));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40100), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.IsMovieCandidate.ShouldBeTrue();
        result.ForeignName.ShouldBe("The Jungle Book");
        result.RuvRuntimeMinutes.ShouldBe(75);
        result.TmdbMovieId.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNoRuntimeWhenNoEpisodeIsSynced()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40101)
            .WithMovieCandidate()
            .Build();
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40101), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.RuvRuntimeMinutes.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsTheTmdbIdTitleYearAndRadarrStatusOfAMatchedMovie()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        IRequestHandler<GetProgramQuery, ProgramSummary?> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(40102)
            .Build();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(9325).WithName("The Jungle Book").WithYear(1967).Build();
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Downloaded));
        program.MatchTmdb(movie);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Act
        ProgramSummary? result = await handler.Handle(new GetProgramQuery(40102), cancellationToken);

        // Assert
        result.ShouldNotBeNull();
        result.IsMovieMatch.ShouldBeTrue();
        result.IsMovieCandidate.ShouldBeFalse();
        result.TmdbMovieId.ShouldBe(9325);
        result.TmdbTitle.ShouldBe("The Jungle Book");
        result.TmdbYear.ShouldBe(1967);
        result.RadarrStatus.ShouldBe(RadarrMovieStatus.Downloaded);
    }

    private async Task SetRadarrConfiguredAsync(bool configured)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ISettingsStore store = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(
            store.Current with { RadarrBaseAddress = configured ? "http://radarr:7878" : "", RadarrApiKey = configured ? "key" : "" },
            TestContext.Current.CancellationToken);
    }

    private async Task SetSonarrConfiguredAsync(bool configured, string baseAddress = "http://sonarr:8989/")
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ISettingsStore store = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(
            store.Current with { SonarrBaseAddress = configured ? baseAddress : "", SonarrApiKey = configured ? "key" : "" },
            TestContext.Current.CancellationToken);
    }

    private static RuvProgram SeriesProgram(int ruvId, string? sonarrTitleSlug)
    {
        RuvProgram program = RuvProgram.Create(ruvId, "RÚV", $"Series {ruvId}", null, multipleEpisodes: true);
        TvdbSeries series = new TvdbSeriesBuilder().WithId(ruvId).Build();
        series.UpdateSonarrTitleSlug(sonarrTitleSlug);
        program.MatchTvdb(series);
        return program;
    }

    [Fact]
    public async Task ReturnsTheSonarrUrl_WhenSonarrHoldsTheSeries()
    {
        // Arrange
        await SetSonarrConfiguredAsync(true, "http://h/sonarr/");
        await SaveAsync(SeriesProgram(84001, "radherrann"));

        // Act
        ProgramSummary? result = await GetAsync(84001);

        // Assert
        result!.SonarrUrl.ShouldBe(new Uri("http://h/sonarr/series/radherrann"));
    }

    [Fact]
    public async Task ReturnsNoSonarrUrl_WhenSonarrDoesNotHoldTheSeries()
    {
        // Arrange
        await SetSonarrConfiguredAsync(true);
        await SaveAsync(SeriesProgram(84002, null));

        // Act
        ProgramSummary? result = await GetAsync(84002);

        // Assert
        result!.SonarrUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNoSonarrUrl_WhenSonarrIsNotConfigured()
    {
        // Arrange
        await SetSonarrConfiguredAsync(false);
        await SaveAsync(SeriesProgram(84003, "radherrann"));

        // Act
        ProgramSummary? result = await GetAsync(84003);

        // Assert
        result!.SonarrUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsTheRadarrUrl_WhenRadarrHoldsTheMovie()
    {
        // Arrange
        await SetRadarrConfiguredAsync(true);
        TmdbMovie movie = TmdbMovie.Create(8500, "Home Alone", 1990);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.NotTracked));
        await SaveAsync(MatchedMovieProgram(85001, movie));

        // Act
        ProgramSummary? result = await GetAsync(85001);

        // Assert
        result!.RadarrUrl.ShouldBe(new Uri("http://radarr:7878/movie/8500"));
        result.SonarrUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNoRadarrUrl_WhenRadarrDoesNotHoldTheMovie()
    {
        // Arrange
        await SetRadarrConfiguredAsync(true);
        TmdbMovie movie = TmdbMovie.Create(8501, "Rams", 2015);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Absent);
        await SaveAsync(MatchedMovieProgram(85002, movie));

        // Act
        ProgramSummary? result = await GetAsync(85002);

        // Assert
        result!.RadarrUrl.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNoRadarrUrl_WhenRadarrIsNotConfigured()
    {
        // Arrange
        await SetRadarrConfiguredAsync(false);
        TmdbMovie movie = TmdbMovie.Create(8502, "Paddington", 2014);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Downloaded));
        await SaveAsync(MatchedMovieProgram(85003, movie));

        // Act
        ProgramSummary? result = await GetAsync(85003);

        // Assert
        result!.RadarrUrl.ShouldBeNull();
    }

    private async Task<ProgramSummary?> GetAsync(int ruvId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRequestHandler<GetProgramQuery, ProgramSummary?>>()
            .Handle(new GetProgramQuery(ruvId), TestContext.Current.CancellationToken);
    }

    private async Task SaveAsync(params object[] entities)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        dbContext.AddRange(entities);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static RuvProgram MatchedMovieProgram(int ruvId, TmdbMovie movie)
    {
        RuvProgram program = RuvProgram.Create(ruvId, "RÚV", $"Movie {ruvId}", null, multipleEpisodes: false, movieCandidate: true);
        program.TryAddEpisode($"M{ruvId}", new Uri($"https://example.com/{ruvId}.mp4"), "Mynd", "d", DateTime.UtcNow, TimeSpan.FromMinutes(90));
        program.MatchTmdb(movie);
        return program;
    }

    [Fact]
    public async Task SetsTheMovieLibraryStatus_FromTheDownloadsOfEveryProgramMatchedToTheSameMovie()
    {
        // Arrange
        await SetRadarrConfiguredAsync(true);
        TmdbMovie movie = TmdbMovie.Create(8100, "Home Alone", 1990);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        RuvProgram first = MatchedMovieProgram(81001, movie);
        RuvProgram rerun = MatchedMovieProgram(81002, movie);
        await SaveAsync(first, rerun, new DownloadQueueItemBuilder().WithEpisode(rerun.Episodes.Single()).Failed("boom").Build());

        // Act
        ProgramSummary? result = await GetAsync(81001);

        // Assert
        result!.LibraryStatus!.Status.ShouldBe(LibraryStatus.Failed);
        result.LibraryStatus.RetryEpisodeRuvId.ShouldBe("M81002");
    }

    [Fact]
    public async Task SetsNoLibraryStatus_WhenRadarrIsNotConfigured()
    {
        // Arrange
        await SetRadarrConfiguredAsync(false);
        TmdbMovie movie = TmdbMovie.Create(8200, "Rams", 2015);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        await SaveAsync(MatchedMovieProgram(82001, movie));

        // Act
        ProgramSummary? result = await GetAsync(82001);

        // Assert
        result!.LibraryStatus.ShouldBeNull();
    }

    [Fact]
    public async Task SetsNoLibraryStatus_ForAProgramThatIsNotAMovie()
    {
        // Arrange
        await SetRadarrConfiguredAsync(true);
        await SaveAsync(RuvProgram.Create(83001, "RÚV", "Þáttaröð", null, multipleEpisodes: true));

        // Act
        ProgramSummary? result = await GetAsync(83001);

        // Assert
        result!.LibraryStatus.ShouldBeNull();
    }
}
