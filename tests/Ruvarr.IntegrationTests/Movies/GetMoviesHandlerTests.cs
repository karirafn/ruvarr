using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Movies.Queries.GetMovies;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Movies;

public sealed class GetMoviesHandlerTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private static readonly GetMoviesQuery All = new(null, null, null);

    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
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
        IReadOnlyList<MovieSummary> matchedOnly = await QueryAsync(new(true, null, null));
        IReadOnlyList<MovieSummary> unmatchedOnly = await QueryAsync(new(false, null, null));
        IReadOnlyList<MovieSummary> pendingOnly = await QueryAsync(new(null, null, true));
        IReadOnlyList<MovieSummary> notPending = await QueryAsync(new(null, null, false));

        // Assert
        matchedOnly.Select(m => m.ProgramRuvId).ShouldBe([20]);
        unmatchedOnly.Select(m => m.ProgramRuvId).ShouldBe([21, 22]);
        pendingOnly.Select(m => m.ProgramRuvId).ShouldBe([22]);
        notPending.Select(m => m.ProgramRuvId).ShouldBe([21, 20]);
    }

    [Fact]
    public async Task RadarrFilterKeepsOnlyMatchedProgramsWithThatStatus()
    {
        // Arrange
        RuvProgram tracked = RuvProgram.Create(30, "RÚV", "Tracked", null, multipleEpisodes: false, movieCandidate: true);
        TmdbMovie missingMovie = TmdbMovie.Create(502, "Riða", 2024);
        missingMovie.UpdateRadarrStatus(RadarrMovieStatus.Missing);
        tracked.MatchTmdb(missingMovie);
        RuvProgram unmatched = RuvProgram.Create(31, "RÚV", "Unmatched", null, multipleEpisodes: false, movieCandidate: true);
        await SaveAsync(tracked, unmatched);

        // Act
        IReadOnlyList<MovieSummary> missing = await QueryAsync(new(null, RadarrMovieStatus.Missing, null));
        IReadOnlyList<MovieSummary> notTracked = await QueryAsync(new(null, RadarrMovieStatus.NotTracked, null));

        // Assert
        missing.Select(m => m.ProgramRuvId).ShouldBe([30]);
        notTracked.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReportsRuntimeAndTheNewestDownload()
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
        movie.Download.ShouldNotBeNull();
        movie.Download.EpisodeRuvId.ShouldBe("E1");
        movie.Download.Status.ShouldBe(DownloadQueueStatus.Failed);
        movie.Download.CanRetry.ShouldBeTrue();
        movie.Download.NextRetryAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task ShowsNoDownloadWhenNoEpisodeHasAnItem()
    {
        // Arrange
        await SaveAsync(RuvProgram.Create(50, "RÚV", "No episode yet", null, multipleEpisodes: false, movieCandidate: true));

        // Act
        IReadOnlyList<MovieSummary> result = await QueryAsync(All);

        // Assert
        result.Single().Download.ShouldBeNull();
        result.Single().RuntimeMinutes.ShouldBeNull();
    }
}
