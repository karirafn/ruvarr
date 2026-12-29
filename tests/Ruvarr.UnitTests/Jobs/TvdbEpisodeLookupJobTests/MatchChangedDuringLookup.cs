using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbEpisodeLookup;
using Ruvarr.TvdbEpisodeLookup.Jobs;
using Ruvarr.TvdbEpisodeLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TvdbEpisodeLookupJobTests;

public sealed class MatchChangedDuringLookup
{
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ITvdbEpisodeMatcher _matcher = Substitute.For<ITvdbEpisodeMatcher>();
    private readonly TvdbEpisodeLookupNotifier _notifier = new();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public MatchChangedDuringLookup()
    {
        _sonarr.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MissingEpisode>());
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Ruvarr.Infrastructure.Sonarr.Models.Series>());
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            TvdbApiKey: "tvdb-key", TmdbApiKey: "tmdb-key"));
        _tvdb.GetSeriesAsync(1000, Arg.Any<CancellationToken>()).Returns(new TvdbSeriesDataBuilder().WithId(1000).Build());
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private TvdbEpisodeLookupJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<TvdbEpisodeLookupJob>.Instance,
        dbContext, _tvdb, _sonarr, _notifier, new DomainEventBroadcaster(), _settingsStore, _matcher, new ProgramRefreshFailures());

    private async Task ArrangeMatchedProgramAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMultipleEpisodes().Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com"), "Þáttur 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _notifier.Enqueue(1, program.Name);
    }

    // The matcher links the episode while, in another scope, the user changes the program's match.
    private void MatchWhileTheUser(Action<RuvProgram> change) =>
        _matcher.MatchAsync(Arg.Any<EpisodeMatchingContext>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                call.Arg<EpisodeMatchingContext>().Program.Episodes[0].Match(5001, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);

                using RuvarrDbContext userContext = CreateDbContext();
                RuvProgram stored = await userContext.Set<RuvProgram>()
                    .Include(x => x.Episodes).ThenInclude(x => x.TvdbEpisodes)
                    .SingleAsync(x => x.RuvId == 1, CancellationToken.None);
                change(stored);
                await userContext.SaveChangesAsync(CancellationToken.None);
            });

    private async Task<RuvProgram> LoadAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        return await dbContext.Set<RuvProgram>()
            .Include(x => x.Episodes).ThenInclude(x => x.TvdbEpisodes)
            .SingleAsync(x => x.RuvId == 1, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SavesNothing_WhenTheMatchWasRemovedDuringTheLookup()
    {
        // Arrange
        await ArrangeMatchedProgramAsync();
        MatchWhileTheUser(x => x.LeaveUnmatched());
        using RuvarrDbContext dbContext = CreateDbContext();

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram stored = await LoadAsync();
        stored.IsLeftUnmatched.ShouldBeTrue();
        stored.Episodes.ShouldHaveSingleItem().TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public async Task SavesNothing_WhenTheProgramWasMatchedToAnotherSeriesDuringTheLookup()
    {
        // Arrange
        await ArrangeMatchedProgramAsync();
        MatchWhileTheUser(x => x.MatchTvdb(new TvdbSeriesBuilder().WithId(2000).Build()));
        using RuvarrDbContext dbContext = CreateDbContext();

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram stored = await LoadAsync();
        stored.Episodes.ShouldHaveSingleItem().TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public async Task SavesTheLinks_WhenTheMatchIsUnchanged()
    {
        // Arrange
        await ArrangeMatchedProgramAsync();
        MatchWhileTheUser(_ => { });
        using RuvarrDbContext dbContext = CreateDbContext();

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        RuvProgram stored = await LoadAsync();
        stored.Episodes.ShouldHaveSingleItem().TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(5001);
    }
}
