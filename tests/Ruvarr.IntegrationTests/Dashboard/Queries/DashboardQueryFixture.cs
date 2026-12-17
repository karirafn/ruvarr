using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Time;

namespace Ruvarr.IntegrationTests.Dashboard.Queries;

internal static class DashboardQueryFixture
{
    internal static WebApplicationFactory<Program> At(this IntegrationTestFactory factory, DateTimeOffset now) =>
        factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedTimeProvider(now));
            }));

    internal static async Task ResetDatabaseAsync(this IntegrationTestFactory factory)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    // The domain stamps Created from the wall clock; only a backdate puts a row on an earlier day.
    internal static async Task BackdateEpisodeAsync(this RuvarrDbContext dbContext, string ruvId, DateTime created, CancellationToken cancellationToken)
    {
        RuvEpisode episode = await dbContext.Set<RuvEpisode>().SingleAsync(e => e.RuvId == ruvId, cancellationToken);
        dbContext.Entry(episode).Property(nameof(RuvEpisode.Created)).CurrentValue = created;
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    internal static async Task BackdateProgramAsync(this RuvarrDbContext dbContext, int ruvId, DateTime created, CancellationToken cancellationToken)
    {
        RuvProgram program = await dbContext.Set<RuvProgram>().SingleAsync(p => p.RuvId == ruvId, cancellationToken);
        dbContext.Entry(program).Property(nameof(RuvProgram.Created)).CurrentValue = created;
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
