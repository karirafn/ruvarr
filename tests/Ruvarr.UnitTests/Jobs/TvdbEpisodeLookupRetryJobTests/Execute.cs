using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbEpisodeLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TvdbEpisodeLookupRetryJobTests;

public sealed class Execute
{
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly TvdbEpisodeLookupNotifier _notifier = new();

    public Execute()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private TvdbEpisodeLookupRetryJob CreateJob(RuvarrDbContext dbContext) =>
        new(NullLogger<TvdbEpisodeLookupRetryJob>.Instance, dbContext, _notifier);

    private static async Task<RuvEpisode> AddEpisodeAsync(
        RuvarrDbContext dbContext, int ruvId, bool withSeries, bool matched, DateTime? nextLookup)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName($"Program {ruvId}").WithMultipleEpisodes().Build();
        if (withSeries)
        {
            program.MatchTvdb(TvdbSeries.Create(id: ruvId, name: "Series", slug: "series"));
        }

        dbContext.Set<RuvProgram>().Add(program);
        RuvEpisode episode = RuvEpisode.Create(program, $"ep{ruvId}", new Uri("http://test.com"), "Ep", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        if (matched)
        {
            episode.Match(tvdbId: 100 + ruvId, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic, hasIslTranslation: false);
        }

        dbContext.Set<RuvEpisode>().Add(episode);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        if (nextLookup is not null)
        {
            dbContext.Entry(episode).Property(x => x.NextLookup).CurrentValue = nextLookup;
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        return episode;
    }

    [Fact]
    public async Task EnqueuesProgramWhenUnmatchedEpisodeHasNoNextLookup()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddEpisodeAsync(dbContext, 1, withSeries: true, matched: false, nextLookup: null);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.Select(x => x.RuvId).ShouldBe([1]);
    }

    [Fact]
    public async Task EnqueuesProgramWhenNextLookupHasPassed()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddEpisodeAsync(dbContext, 1, withSeries: true, matched: false, nextLookup: DateTime.UtcNow.AddMinutes(-1));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.Select(x => x.RuvId).ShouldBe([1]);
    }

    [Fact]
    public async Task DoesNotEnqueueProgramWhenNextLookupIsInTheFuture()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddEpisodeAsync(dbContext, 1, withSeries: true, matched: false, nextLookup: DateTime.UtcNow.AddHours(1));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task DoesNotEnqueueProgramWhenAllEpisodesAreMatched()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddEpisodeAsync(dbContext, 1, withSeries: true, matched: true, nextLookup: null);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task DoesNotEnqueueProgramWithoutTvdbSeries()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddEpisodeAsync(dbContext, 1, withSeries: false, matched: false, nextLookup: null);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsProgramQueuedOnceWhenAlreadyQueued()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddEpisodeAsync(dbContext, 1, withSeries: true, matched: false, nextLookup: null);
        _notifier.Enqueue(1, "Program 1");

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.Count(x => x.RuvId == 1).ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotEnqueueProgramWhoseOnlyUnmatchedEpisodesHadTheirMatchRemoved()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvEpisode episode = await AddEpisodeAsync(dbContext, 1, withSeries: true, matched: true, nextLookup: null);
        episode.LeaveUnmatched();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _notifier.Items.ShouldBeEmpty();
    }
}
