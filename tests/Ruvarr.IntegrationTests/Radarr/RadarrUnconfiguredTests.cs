using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using NSubstitute;

using Quartz;

using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.IntegrationTests.Radarr;

public sealed class RadarrUnconfiguredTests : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private readonly SonarrStubHandler _sonarr = new();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly WebApplicationFactory<Program> _host;

    public RadarrUnconfiguredTests(IntegrationTestFactory factory)
    {
        _host = factory.WithSonarrHandler(_sonarr, services =>
        {
            services.RemoveAll<IRadarrClient>();
            services.AddSingleton(_radarr);
            services.RemoveAll<IRuvClient>();
            services.AddSingleton(Substitute.For<IRuvClient>());
        });
    }

    public async ValueTask InitializeAsync()
    {
        ISettingsStore store = _host.Services.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(
            store.Current with
            {
                SonarrBaseAddress = "http://sonarr.test",
                SonarrApiKey = "test-key",
                RadarrBaseAddress = "",
                RadarrApiKey = "",
            },
            TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _sonarr.Dispose();
    }

    [Fact]
    public async Task NoJobCallsRadarrWhenRadarrIsNotConfigured()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Type[] jobTypes = [.. typeof(RuvarrSettings).Assembly.GetTypes()
            .Where(t => typeof(IJob).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })];
        jobTypes.Select(t => t.Name).ShouldContain("RuvEpisodesSyncJob");
        jobTypes.Select(t => t.Name).ShouldContain("DownloadQueueProcessor");
        jobTypes.Select(t => t.Name).ShouldContain("SonarrFolderCheckJob");
        jobTypes.Select(t => t.Name).ShouldContain("SonarrWebhookReconcileJob");
        jobTypes.Select(t => t.Name).ShouldContain("RadarrWebhookReconcileJob");
        jobTypes.Select(t => t.Name).ShouldContain("RadarrFolderCheckJob");

        // Act
        foreach (Type jobType in jobTypes)
        {
            await RunJobAsync(jobType, cancellationToken);
        }

        // Assert
        _sonarr.Requests.ShouldNotBeEmpty("the jobs ran far enough to reach Sonarr");
        _radarr.ReceivedCalls().ShouldBeEmpty();
    }

    private async Task RunJobAsync(Type jobType, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IJob job = (IJob)ActivatorUtilities.CreateInstance(scope.ServiceProvider, jobType);
        IJobExecutionContext context = Substitute.For<IJobExecutionContext>();
        context.MergedJobDataMap.Returns(new JobDataMap());

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            await job.Execute(context, timeout.Token);
        }
#pragma warning disable CA1031 // A job failing on its stubbed dependencies is irrelevant here; only Radarr calls are asserted.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Deliberately ignored: see the pragma above.
        }
    }
}