using System.Globalization;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Movies.Queries.GetMovies;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Movies;

public sealed class GetMoviesHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private static readonly GetMoviesQuery All = new(null, LibraryStatusFilter.All, null, null);

    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
        await SetRadarrConfiguredAsync(true);
    }

    private async Task SetRadarrConfiguredAsync(bool configured)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ISettingsStore store = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(
            store.Current with { RadarrBaseAddress = configured ? "http://radarr:7878" : "", RadarrApiKey = configured ? "key" : "" },
            TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<IReadOnlyList<MovieSummary>> QueryAsync(GetMoviesQuery query)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider
            .GetRequiredService<IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>>>()
            .Handle(query, TestContext.Current.CancellationToken);
    }

    private async Task SaveAsync(params object[] entities)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        dbContext.AddRange(entities);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ListsCandidatesAndMatchedProgramsButNotSeriesOrPlainSingleEpisodePrograms()
    {
        // Arrange
        RuvProgram candidate = RuvProgram.Create(1, "RÚV", "Candidate", null, multipleEpisodes: false, movieCandidate: true);
        RuvProgram matchedNotCandidate = RuvProgram.Create(2, "RÚV", "Lost candidacy", null, multipleEpisodes: false);
        matchedNotCandidate.MatchTmdb(TmdbMovie.Create(500, "Home Alone", 1990));
        RuvProgram series = RuvProgram.Create(3, "RÚV", "Series", null, multipleEpisodes: true);
        RuvProgram plain = RuvProgram.Create(4, "RÚV", "Concert", null, multipleEpisodes: false);
        await SaveAsync(candidate, matchedNotCandidate, series, plain);

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        result.Select(m => m.ProgramRuvId).ShouldBe([1, 2]);
        result[1].TmdbTitle.ShouldBe("Home Alone");
        result[1].TmdbYear.ShouldBe(1990);
        result[1].RadarrStatus.ShouldBe(RadarrMovieStatus.NotTracked);
        result[0].TmdbTitle.ShouldBeNull();
        result[0].RadarrStatus.ShouldBeNull();
    }

    [Fact]
    public async Task ProgramsStaysSeriesOnlyForASingleEpisodeCandidate()
    {
        // Arrange
        await SaveAsync(RuvProgram.Create(10, "RÚV", "Candidate", null, multipleEpisodes: false, movieCandidate: true));

        // Act
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        List<ProgramSummary> programs = await scope.ServiceProvider
            .GetRequiredService<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>()
            .Handle(new GetProgramsQuery(null, null, null, null, null, null, null), TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        programs.ShouldNotContain(p => p.ProgramRuvId == 10);
    }

    [Fact]
    public async Task ListsACandidateWhoseMatchWasRemoved_AsLeftUnmatched_UnderUnmatchedButNotPending()
    {
        // Arrange
        RuvProgram leftUnmatched = RuvProgram.Create(20, "RÚV", "Left", null, multipleEpisodes: false, movieCandidate: true);
        leftUnmatched.ScheduleLookup();
        leftUnmatched.MatchTmdb(TmdbMovie.Create(501, "Wrong Movie", 1990));
        leftUnmatched.LeaveUnmatched();
        RuvProgram unmatched = RuvProgram.Create(21, "RÚV", "Plain", null, multipleEpisodes: false, movieCandidate: true);
        await SaveAsync(leftUnmatched, unmatched);

        // Act
        IReadOnlyList<MovieSummary> notMatched = await QueryAsync(new GetMoviesQuery(false, LibraryStatusFilter.All, null, null));
        IReadOnlyList<MovieSummary> pending = await QueryAsync(new GetMoviesQuery(null, LibraryStatusFilter.All, true, null));

        // Assert
        notMatched.Single(m => m.ProgramRuvId == 20).IsLeftUnmatched.ShouldBeTrue();
        notMatched.Single(m => m.ProgramRuvId == 21).IsLeftUnmatched.ShouldBeFalse();
        pending.ShouldNotContain(m => m.ProgramRuvId == 20);
    }

    [Fact]
    public async Task FiltersByMatchAndPending()
    {
        // Arrange
        RuvProgram matched = RuvProgram.Create(20, "RÚV", "Matched", null, multipleEpisodes: false, movieCandidate: true);
        matched.MatchTmdb(TmdbMovie.Create(501, "Encanto", 2021));
        RuvProgram unmatchedIdle = RuvProgram.Create(21, "RÚV", "Idle", null, multipleEpisodes: false, movieCandidate: true);
        RuvProgram unmatchedPending = RuvProgram.Create(22, "RÚV", "Pending", null, multipleEpisodes: false, movieCandidate: true);
        unmatchedPending.ScheduleLookup();
        await SaveAsync(matched, unmatchedIdle, unmatchedPending);

        // Act
        IReadOnlyList<MovieSummary> matchedOnly = await QueryAsync(new(true, LibraryStatusFilter.All, null, null));
        IReadOnlyList<MovieSummary> unmatchedOnly = await QueryAsync(new(false, LibraryStatusFilter.All, null, null));
        IReadOnlyList<MovieSummary> pendingOnly = await QueryAsync(new(null, LibraryStatusFilter.All, true, null));
        IReadOnlyList<MovieSummary> notPending = await QueryAsync(new(null, LibraryStatusFilter.All, false, null));

        // Assert
        matchedOnly.Select(m => m.ProgramRuvId).ShouldBe([20]);
        unmatchedOnly.Select(m => m.ProgramRuvId).ShouldBe([21, 22]);
        pendingOnly.Select(m => m.ProgramRuvId).ShouldBe([22]);
        notPending.Select(m => m.ProgramRuvId).ShouldBe([21, 20]);
    }

    [Fact]
    public async Task FiltersByType()
    {
        // Arrange
        RuvProgram film = RuvProgram.Create(23, "RÚV", "Film", null, multipleEpisodes: false, movieCandidate: true, film: true);
        RuvProgram documentary = RuvProgram.Create(24, "RÚV", "Documentary", null, multipleEpisodes: false, movieCandidate: true);
        await SaveAsync(film, documentary);

        // Act
        IReadOnlyList<MovieSummary> films = await QueryAsync(new(null, LibraryStatusFilter.All, null, true));
        IReadOnlyList<MovieSummary> documentaries = await QueryAsync(new(null, LibraryStatusFilter.All, null, false));
        IReadOnlyList<MovieSummary> all = await QueryAsync(All);

        // Assert
        films.Select(m => m.ProgramRuvId).ShouldBe([23]);
        documentaries.Select(m => m.ProgramRuvId).ShouldBe([24]);
        all.Select(m => m.ProgramRuvId).ShouldBe([24, 23]);
    }

    [Fact]
    public async Task CombinesTypeAndMatchFilters()
    {
        // Arrange
        RuvProgram matchedFilm = RuvProgram.Create(25, "RÚV", "Matched film", null, multipleEpisodes: false, movieCandidate: true, film: true);
        matchedFilm.MatchTmdb(TmdbMovie.Create(503, "Encanto", 2021));
        RuvProgram unmatchedFilm = RuvProgram.Create(26, "RÚV", "Unmatched film", null, multipleEpisodes: false, movieCandidate: true, film: true);
        RuvProgram unmatchedDocumentary = RuvProgram.Create(27, "RÚV", "Unmatched documentary", null, multipleEpisodes: false, movieCandidate: true);
        await SaveAsync(matchedFilm, unmatchedFilm, unmatchedDocumentary);

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(new(false, LibraryStatusFilter.All, null, true));

        // Assert
        result.Select(m => m.ProgramRuvId).ShouldBe([26]);
    }

    [Fact]
    public async Task StatusFilterKeepsOnlyMoviesWithThatLibraryStatus()
    {
        // Arrange
        RuvProgram tracked = RuvProgram.Create(30, "RÚV", "Tracked", null, multipleEpisodes: false, movieCandidate: true);
        TmdbMovie missingMovie = TmdbMovie.Create(502, "Riða", 2024);
        missingMovie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        tracked.MatchTmdb(missingMovie);
        RuvProgram unmatched = RuvProgram.Create(31, "RÚV", "Unmatched", null, multipleEpisodes: false, movieCandidate: true);
        await SaveAsync(tracked, unmatched);

        // Act
        IReadOnlyList<MovieSummary> missing = await QueryAsync(new(null, LibraryStatusFilter.Missing, null, null));
        IReadOnlyList<MovieSummary> notTracked = await QueryAsync(new(null, LibraryStatusFilter.NotTracked, null, null));
        IReadOnlyList<MovieSummary> all = await QueryAsync(All);

        // Assert
        missing.Select(m => m.ProgramRuvId).ShouldBe([30]);
        notTracked.ShouldBeEmpty();
        all.Select(m => m.ProgramRuvId).ShouldBe([30, 31]);
    }

    // A Missing movie with an episode and no unfinished item gets a download queued on save (MovieMissingEvent), so a test of plain Missing leaves out the episode.
    private static RuvProgram MatchedProgram(int ruvId, string name, TmdbMovie movie, bool withEpisode = true)
    {
        RuvProgram program = RuvProgram.Create(ruvId, "RÚV", name, null, multipleEpisodes: false, movieCandidate: true);
        if (withEpisode)
        {
            program.TryAddEpisode($"E{ruvId}", new Uri($"https://example.com/{ruvId}.mp4"), name, "d", DateTime.UtcNow, TimeSpan.FromMinutes(90));
        }

        program.MatchTmdb(movie);
        return program;
    }

    private static TmdbMovie Movie(int tmdbId, RadarrMovieStatus status)
    {
        TmdbMovie movie = TmdbMovie.Create(tmdbId, $"Movie {tmdbId}", 2000);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(status));
        return movie;
    }

    [Theory]
    [InlineData(LibraryStatusFilter.InLibrary, new[] { 60, 61 })]
    [InlineData(LibraryStatusFilter.Downloading, new[] { 62, 63, 64 })]
    [InlineData(LibraryStatusFilter.Failed, new[] { 65, 66 })]
    [InlineData(LibraryStatusFilter.Missing, new[] { 67 })]
    [InlineData(LibraryStatusFilter.NotTracked, new[] { 68 })]
    [InlineData(LibraryStatusFilter.All, new[] { 60, 61, 62, 63, 64, 65, 66, 67, 68, 69 })]
    public async Task StatusFilterSelectsByTheDisplayedLibraryStatus(LibraryStatusFilter filter, int[] expected)
    {
        // Arrange
        RuvProgram inLibrary = MatchedProgram(60, "A in library", Movie(600, RadarrMovieStatus.Downloaded));
        RuvProgram viaRuvarr = MatchedProgram(61, "B via Ruvarr", Movie(601, RadarrMovieStatus.Downloaded));
        RuvProgram downloading = MatchedProgram(62, "C downloading", Movie(602, RadarrMovieStatus.Missing));
        RuvProgram pending = MatchedProgram(63, "D pending", Movie(603, RadarrMovieStatus.Missing));
        RuvProgram importing = MatchedProgram(64, "E importing", Movie(604, RadarrMovieStatus.Missing));
        RuvProgram failed = MatchedProgram(65, "F failed", Movie(605, RadarrMovieStatus.Missing));
        RuvProgram exhausted = MatchedProgram(66, "G exhausted", Movie(606, RadarrMovieStatus.Missing));
        RuvProgram missing = MatchedProgram(67, "H missing", Movie(607, RadarrMovieStatus.Missing), withEpisode: false);
        RuvProgram notTracked = MatchedProgram(68, "I not tracked", Movie(608, RadarrMovieStatus.NotTracked));
        RuvProgram noStatus = RuvProgram.Create(69, "RÚV", "J no status", null, multipleEpisodes: false, movieCandidate: true);
        DownloadQueueItem downloadingItem = new DownloadQueueItemBuilder().WithEpisode(downloading.Episodes.Single()).Build();
        downloadingItem.MarkDownloading();
        DownloadQueueItem importingItem = new DownloadQueueItemBuilder().WithEpisode(importing.Episodes.Single()).Build();
        importingItem.MarkDownloading();
        importingItem.MarkImportRequested();
        importingItem.MarkDownloaded();
        await SaveAsync(
            inLibrary, viaRuvarr, downloading, pending, importing, failed, exhausted, missing, notTracked, noStatus,
            new DownloadQueueItemBuilder().WithEpisode(viaRuvarr.Episodes.Single()).Downloaded().Build(),
            downloadingItem,
            new DownloadQueueItemBuilder().WithEpisode(pending.Episodes.Single()).Build(),
            importingItem,
            new DownloadQueueItemBuilder().WithEpisode(failed.Episodes.Single()).Failed("boom").Build(),
            new DownloadQueueItemBuilder().WithEpisode(exhausted.Episodes.Single()).Exhausted().Build());

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(new(null, filter, null, null));

        // Assert
        result.Select(m => m.ProgramRuvId).ShouldBe(expected);
    }

    [Fact]
    public async Task CountsTheDownloadsOfEveryProgramMatchedToTheSameMovie()
    {
        // Arrange
        TmdbMovie shared = Movie(700, RadarrMovieStatus.Missing);
        RuvProgram first = MatchedProgram(70, "Aleinn heima", shared);
        RuvProgram rerun = MatchedProgram(71, "Aleinn heima (endursýning)", shared);
        RuvProgram other = MatchedProgram(72, "Annað", Movie(701, RadarrMovieStatus.NotTracked));
        await SaveAsync(first, rerun, other, new DownloadQueueItemBuilder().WithEpisode(rerun.Episodes.Single()).Failed("boom").Build());

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        MovieSummary firstRow = result.Single(m => m.ProgramRuvId == 70);
        firstRow.LibraryStatus.ShouldNotBeNull();
        firstRow.LibraryStatus.Status.ShouldBe(LibraryStatus.Failed);
        firstRow.LibraryStatus.RetryEpisodeRuvId.ShouldBe("E71");
        result.Single(m => m.ProgramRuvId == 71).LibraryStatus!.Status.ShouldBe(LibraryStatus.Failed);
        result.Single(m => m.ProgramRuvId == 72).LibraryStatus!.Status.ShouldBe(LibraryStatus.NotTracked);
    }

    [Theory]
    [InlineData(true, 73)]
    [InlineData(false, 74)]
    public async Task TypeFilterStillCountsTheDownloadsOfEveryProgramMatchedToTheSameMovie(bool isFilm, int listedRuvId)
    {
        // Arrange
        TmdbMovie shared = Movie(702, RadarrMovieStatus.Missing);
        RuvProgram film = MatchedProgram(73, "Aleinn heima", shared);
        film.UpdateIsFilm(true);
        RuvProgram documentary = MatchedProgram(74, "Aleinn heima (endursýning)", shared);
        DownloadQueueItem failedItem = new DownloadQueueItemBuilder()
            .WithEpisode((isFilm ? documentary : film).Episodes.Single())
            .Failed("boom")
            .Build();
        await SaveAsync(film, documentary, failedItem);

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(new(null, LibraryStatusFilter.All, null, isFilm));

        // Assert
        MovieSummary row = result.ShouldHaveSingleItem();
        row.ProgramRuvId.ShouldBe(listedRuvId);
        row.LibraryStatus.ShouldNotBeNull();
        row.LibraryStatus.Status.ShouldBe(LibraryStatus.Failed);
    }

    [Fact]
    public async Task ShowsNoStatusAndFiltersEverythingOut_WhenRadarrIsNotConfigured()
    {
        // Arrange
        await SetRadarrConfiguredAsync(false);
        RuvProgram program = MatchedProgram(80, "Hrútar", Movie(800, RadarrMovieStatus.Missing));
        await SaveAsync(program, new DownloadQueueItemBuilder().WithEpisode(program.Episodes.Single()).Failed("boom").Build());

        // Act
        IReadOnlyList<MovieSummary> all = await QueryAsync(All);
        IReadOnlyList<MovieSummary> failed = await QueryAsync(new(null, LibraryStatusFilter.Failed, null, null));
        IReadOnlyList<MovieSummary> missing = await QueryAsync(new(null, LibraryStatusFilter.Missing, null, null));

        // Assert
        all.Single().LibraryStatus.ShouldBeNull();
        all.Single().RadarrStatus.ShouldBe(RadarrMovieStatus.Missing);
        failed.ShouldBeEmpty();
        missing.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReportsRuntimeAndTheLibraryStatusOfAnUnmatchedProgramsOwnDownload()
    {
        // Arrange
        RuvProgram program = RuvProgram.Create(40, "RÚV", "Aleinn heima", "Home Alone", multipleEpisodes: false, movieCandidate: true);
        program.TryAddEpisode("E1", new Uri("https://example.com/e1.mp4"), "Aleinn heima", "d", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        RuvEpisode episode = program.Episodes.Single();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Failed("boom").Build();
        await SaveAsync(program, item);

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        MovieSummary movie = result.Single();
        movie.RuntimeMinutes.ShouldBe(98);
        movie.ForeignName.ShouldBe("Home Alone");
        movie.LibraryStatus.ShouldNotBeNull();
        movie.LibraryStatus.Status.ShouldBe(LibraryStatus.Failed);
        movie.LibraryStatus.RetryEpisodeRuvId.ShouldBe("E1");
        movie.LibraryStatus.NextRetryAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task ReportsTheCreatedTimeAndTheExpiryOfTheEpisodeWithTheNewestFirstRun()
    {
        // Arrange
        RuvProgram program = RuvProgram.Create(41, "RÚV", "Aleinn heima", null, multipleEpisodes: false, movieCandidate: true);
        program.TryAddEpisode("E1", new Uri("https://example.com/e1.mp4"), "Aleinn heima", "d", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(90));
        program.TryAddEpisode("E2", new Uri("https://example.com/e2.mp4"), "Aleinn heima", "d", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(98));
        program.Episodes.Single(e => e.RuvId == "E1").UpdateExpiryDate(new DateOnly(2027, 1, 1));
        program.Episodes.Single(e => e.RuvId == "E2").UpdateExpiryDate(new DateOnly(2027, 3, 3));
        await SaveAsync(program);

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        MovieSummary movie = result.Single();
        movie.ExpiryDate.ShouldBe(new DateOnly(2027, 3, 3));
        movie.Created.ShouldBe(program.Created);
    }

    [Fact]
    public async Task ShowsNoStatusWhenNoEpisodeHasAnItemAndNoMovieIsMatched()
    {
        // Arrange
        await SaveAsync(RuvProgram.Create(50, "RÚV", "No episode yet", null, multipleEpisodes: false, movieCandidate: true));

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        result.Single().LibraryStatus.ShouldBeNull();
        result.Single().RuntimeMinutes.ShouldBeNull();
    }

    [Fact]
    public async Task ListsMoviesInIcelandicAlphabeticalOrderRegardlessOfProcessCulture()
    {
        // Arrange
        string[] names = ["Það", "Auðvelt", "Að baki", "Úti", "Ævintýri", "Ísland", "Áfram"];
        await SaveAsync([.. names.Select((n, i) => (object)RuvProgram.Create(100 + i, "RÚV", n, null, multipleEpisodes: false, movieCandidate: true))]);

        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        IReadOnlyList<MovieSummary> result;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

            // Act
            result = await QueryAsync(All);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }

        // Assert
        result.Select(m => m.ProgramName).ToList().ShouldBe(["Að baki", "Auðvelt", "Áfram", "Ísland", "Úti", "Það", "Ævintýri"]);
    }

    private static RuvProgram Candidate(int ruvId, string name, string? foreignName = null, string channel = "RÚV", string? slug = null) =>
        new RuvProgramBuilder()
            .WithRuvId(ruvId)
            .WithName(name)
            .WithForeignName(foreignName)
            .WithChannel(channel)
            .WithSlug(slug)
            .WithMovieCandidate()
            .Build();

    [Theory]
    [InlineData(true, new[] { 90, 92 })]
    [InlineData(false, new[] { 91 })]
    [InlineData(null, new[] { 90, 91, 92 })]
    public async Task ForeignNameFilter_KeepsRowsByWhetherRuvGivesAForeignName(bool? hasForeignName, int[] expected)
    {
        // Arrange
        await SaveAsync(
            Candidate(90, "Aleinn heima", foreignName: "Home Alone"),
            Candidate(91, "Bíó", foreignName: null),
            Candidate(92, "Madeline", foreignName: "Madeline"));

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All with { HasForeignName = hasForeignName });

        // Assert
        result.Select(m => m.ProgramRuvId).ShouldBe(expected);
    }

    [Fact]
    public async Task ProjectsTheChannel()
    {
        // Arrange
        await SaveAsync(Candidate(93, "Hrútar", channel: "RÚV 2"));

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        result.Single().Channel.ShouldBe("RÚV 2");
    }

    [Fact]
    public async Task ProjectsTheProgramRuvUrl_FromTheSlugAndRuvId()
    {
        // Arrange
        await SaveAsync(Candidate(94, "Hrútar", slug: "hrutar"));

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        result.Single().RuvUrl.ShouldBe(new Uri("https://www.ruv.is/sjonvarp/spila/hrutar/94"));
    }

    [Fact]
    public async Task HasNoRuvUrl_WhenTheProgramHasNoSlug()
    {
        // Arrange
        await SaveAsync(Candidate(95, "Hrútar", slug: null));

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        result.Single().RuvUrl.ShouldBeNull();
    }
}
