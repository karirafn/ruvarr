using System.Net;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Polly.Timeout;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Jobs;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class SonarrRequestRejected
{
    private const int RuvProgramId = 301;
    private const string ExistingEpisodeId = "ep-301-1";
    private const string NewEpisodeId = "ep-301-2";
    private const int TvdbSeriesId = 9001;
    private const int TvdbEpisodeId = 5001;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public SonarrRequestRejected()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "Handler is disposed by HttpClient via disposeHandler: true")]
    public async Task WhenEpisodeReadIsRejectedByThePipeline_SavesNewEpisodesAndKeepsStoredStatuses()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using (RuvarrDbContext seedContext = CreateDbContext())
        {
            RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMultipleEpisodes().Build();
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
            program.TryAddEpisode(
                id: ExistingEpisodeId,
                uri: new Uri("http://ruv.is/ep1"),
                title: "Þáttur 1",
                description: string.Empty,
                firstRun: DateTime.UtcNow,
                duration: TimeSpan.FromMinutes(30));
            program.Episodes.Single().Match(TvdbEpisodeId, season: 1, episode: 1, SonarrStatuses.Of(TvdbEpisodeId, SonarrEpisodeStatus.Missing), MatchOrigin.Automatic);
            seedContext.Set<RuvProgram>().Add(program);
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        RuvTvProgram apiResponse = new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes(
            [
                new RuvTvEpisodeBuilder().WithId(ExistingEpisodeId).WithTitle("Þáttur 1").Build(),
                new RuvTvEpisodeBuilder().WithId(NewEpisodeId).WithTitle("Þáttur 2").Build(),
            ])
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)apiResponse);

        using HttpClient httpClient = new(new SonarrHandler(), disposeHandler: true) { BaseAddress = new Uri("http://sonarr") };
        SonarrClient sonarr = new(NullLogger<SonarrClient>.Instance, httpClient);

        _syncQueue.Enqueue(RuvProgramId, "Test Program");
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvEpisodesSyncJob sut = new(
            NullLogger<RuvEpisodesSyncJob>.Instance, _ruv, dbContext, sonarr, _syncQueue,
            Substitute.For<IDomainEventBroadcaster>(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());

        // Act
        await sut.Execute(_context, cancellationToken);

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext();
        List<RuvEpisode> episodes = await assertContext.Set<RuvEpisode>()
            .Include(x => x.TvdbEpisodes)
            .ToListAsync(cancellationToken);
        episodes.Select(x => x.RuvId).ShouldContain(NewEpisodeId);
        episodes.Single(x => x.RuvId == ExistingEpisodeId).TvdbEpisodes.Single().SonarrStatus
            .ShouldBe(SonarrEpisodeStatus.Missing);
    }

    private sealed class SonarrHandler : HttpMessageHandler
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The response is disposed by the HttpClient that receives it")]
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;

            if (path.EndsWith("/series", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { SonarrSeriesBuilder.Build(42, TvdbSeriesId) }, options: RuvarrJson.Default),
                });
            }

            if (path.EndsWith("/episode", StringComparison.Ordinal))
            {
                return Task.FromException<HttpResponseMessage>(new TimeoutRejectedException("timeout"));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(
                    new MissingEpisodesResponse(1, 1, "airDateUtc", "descending", 0, []),
                    options: RuvarrJson.Default),
            });
        }
    }
}
