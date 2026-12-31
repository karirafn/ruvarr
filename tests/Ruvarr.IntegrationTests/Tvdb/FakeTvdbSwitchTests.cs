using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Programs.Queries.GetTvdbSeriesEpisodes;

using Shouldly;

namespace Ruvarr.IntegrationTests.Tvdb;

public sealed class FakeTvdbSwitchTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>
{
    [Fact]
    public async Task ResolvesTheFakeClient_InDevelopmentWithUseFake_DespiteAnHttpBaseAddress()
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Host("Development", useFake: "true");
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();

        // Act
        ITvdbClient client = scope.ServiceProvider.GetRequiredService<ITvdbClient>();

        // Assert
        client.ShouldBeOfType<FakeTvdbClient>();
    }

    [Theory]
    [InlineData(8008, 26)]
    [InlineData(8009, 8)]
    [InlineData(8010, 20)]
    [InlineData(8011, 30)]
    [InlineData(8013, 8)]
    public async Task SeriesEpisodesQuery_ReturnsTheFakeEpisodes(int seriesId, int episodeCount)
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Host("Development", useFake: "true");
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>> handler =
            scope.ServiceProvider.GetRequiredService<IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>>>();

        // Act
        IReadOnlyList<TvdbSeriesEpisode> episodes =
            await handler.Handle(new GetTvdbSeriesEpisodesQuery(seriesId), TestContext.Current.CancellationToken);

        // Assert
        episodes.Count.ShouldBe(episodeCount);
    }

    [Theory]
    [InlineData("Production", "true")]
    [InlineData("Staging", "true")]
    [InlineData("Development", "false")]
    [InlineData("Development", null)]
    public async Task ThrowsTheHttpsError_WhenTheFakeDoesNotApply(string environment, string? useFake)
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Host(environment, useFake);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();

        // Act
        Action resolve = () => scope.ServiceProvider.GetRequiredService<ITvdbClient>();

        // Assert
        resolve.ShouldThrow<InvalidOperationException>().Message.ShouldBe("Tvdb:BaseAddress must use HTTPS.");
    }

    private WebApplicationFactory<Program> Host(string environment, string? useFake) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Tvdb:BaseAddress", "http://127.0.0.1:1");
            if (useFake is not null)
            {
                builder.UseSetting("Tvdb:UseFake", useFake);
            }
        });
}
