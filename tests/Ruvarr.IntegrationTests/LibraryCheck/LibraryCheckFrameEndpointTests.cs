using System.Diagnostics;
using System.Net;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.LibraryCheck;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.LibraryCheck;

public sealed class LibraryCheckFrameEndpointTests(IntegrationTestFactory factory)
    : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private const string Path = "/library-check/frames";

    private readonly string _framesDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ruvarr-frames-{Guid.NewGuid():N}");
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private WebApplicationFactory<Program> _app = null!;

    public async ValueTask InitializeAsync()
    {
        _app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISonarrClient>().AddSingleton(_sonarr);
            services.RemoveAll<IRuvStreamInspector>().AddSingleton(_streamInspector);
            services.RemoveAll<IFfmpegService>().AddSingleton(_ffmpeg);
            services.RemoveAll<LibraryCheckFrames>().AddSingleton(sp =>
                new LibraryCheckFrames(_framesDirectory, sp.GetRequiredService<ILogger<LibraryCheckFrames>>()));
        }));

        await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.Services.GetRequiredService<LibraryCheckService>().StopAsync(CancellationToken.None);
        await _app.DisposeAsync();
        if (Directory.Exists(_framesDirectory))
        {
            Directory.Delete(_framesDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task FrameOfTheCurrentResults_IsServedAsJpeg()
    {
        // Arrange
        LibraryCheckFrameId id = (await GivenAFinishedCheckAsync()).StartFrames!.Kept!.Value;
        using HttpClient client = _app.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync($"{Path}/{id}", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("start 27");
    }

    [Fact]
    public async Task UnknownIdentifier_IsNotFound()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        using HttpClient client = _app.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync($"{Path}/{Guid.NewGuid():N}", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FilePath_IsNotFound()
    {
        // Arrange: a file that exists beside the frames, named by a path instead of an identifier.
        await GivenAFinishedCheckAsync();
        await File.WriteAllTextAsync(System.IO.Path.Combine(_framesDirectory, "secret.jpg"), "secret", TestContext.Current.CancellationToken);
        using HttpClient client = _app.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync($"{Path}/..%2Flibrary-check-frames%2Fsecret.jpg", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FrameWhoseFileIsMissing_IsNotFound()
    {
        // Arrange
        LibraryCheckFrameId id = (await GivenAFinishedCheckAsync()).StartFrames!.Kept!.Value;
        File.Delete(System.IO.Path.Combine(_framesDirectory, $"{id}.jpg"));
        using HttpClient client = _app.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync($"{Path}/{id}", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FrameOfAQueuedRow_IsNotFound()
    {
        // Arrange
        LibraryCheckFrameId id = (await GivenAFinishedCheckAsync()).StartFrames!.Kept!.Value;
        _sonarr.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<SonarrMediaManagementConfig>(new SonarrMediaManagementConfig("/recycle")));
        await _app.Services.GetRequiredService<LibraryCheckService>().ReplaceAsync(["ep1"], TestContext.Current.CancellationToken);
        using HttpClient client = _app.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync($"{Path}/{id}", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // One file with a 2 s start cut and a 3 s end cut; each window's frame n holds "start n" or "end n".
    private async Task<LibraryCheckRow> GivenAFinishedCheckAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using (AsyncServiceScope scope = _app.Services.CreateAsyncScope())
        {
            RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            RuvProgram program = new RuvProgramBuilder().WithRuvId(66701).WithName("Eplabær").WithMultipleEpisodes().Build();
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(667001).Build());
            program.TryAddEpisode("ep1", new Uri("http://ruv.test/ep1.m3u8"), "Skrímslið", "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
            program.Episodes[0].Match(101, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
            dbContext.Set<RuvProgram>().Add(program);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new[] { SonarrSeriesBuilder.Build(id: 42, tvdbId: 667001) });
        _sonarr.GetEpisodesAsync(42, Arg.Any<CancellationToken>()).Returns(new[]
        {
            new SonarrEpisode(301, 42, 101, 1, 1, true, true, 1001,
                new SonarrEpisodeFile(1001, "RUV", new SonarrMediaInfo("23:45", "1920x1080"))),
        });
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(1428);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028"));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new EdgeFrames(
                new EdgeMeasurements([2.0], [new Silence(1.5, 2.5)], 0.1, [5.0], [new Silence(4.0, 5.1)]),
                WriteWindow(call.ArgAt<string>(1), "start"),
                WriteWindow(call.ArgAt<string>(1), "end")));

        LibraryCheckService checks = _app.Services.GetRequiredService<LibraryCheckService>();
        checks.TryStart().ShouldBeTrue();
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (checks.Current is not LibraryCheckState.Finished)
        {
            checks.Current.ShouldNotBeOfType<LibraryCheckState.Failed>();
            stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
            await Task.Delay(20, cancellationToken);
        }

        return checks.Current.Rows.ShouldHaveSingleItem();
    }

    private static WindowFrames WriteWindow(string folder, string window)
    {
        string windowFolder = Directory.CreateDirectory(System.IO.Path.Combine(folder, window)).FullName;
        List<string> paths = [];
        for (int i = 0; i < 80; i++)
        {
            string path = System.IO.Path.Combine(windowFolder, $"{i:000}.jpg");
            File.WriteAllText(path, $"{window} {i}");
            paths.Add(path);
        }

        return new WindowFrames(paths);
    }
}
