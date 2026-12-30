using System.Net;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv;

public sealed class RuvStreamInspectorReadStreamDurationTests
{
    private static readonly Uri PlaylistUri = new("https://ruv.is/stream/index.m3u8");

    private const string MediaPlaylist = """
        #EXTM3U
        #EXT-X-TARGETDURATION:10
        #EXTINF:10.0,
        segment001.ts
        #EXTINF:10.0,
        segment002.ts
        #EXTINF:3.52,
        segment003.ts
        #EXT-X-ENDLIST
        """;

    [Fact]
    public async Task MediaPlaylist_ReturnsTheSumOfItsSegmentLengths()
    {
        // Arrange
        using PlaylistHandler handler = new(new() { [PlaylistUri.AbsoluteUri] = MediaPlaylist });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBe(23.52);
    }

    [Fact]
    public async Task MasterPlaylist_SumsTheHighestBandwidthVariantWithoutReadingSegmentSizes()
    {
        // Arrange
        using PlaylistHandler handler = new(new()
        {
            [PlaylistUri.AbsoluteUri] = """
                #EXTM3U
                #EXT-X-STREAM-INF:BANDWIDTH=800000
                low/index.m3u8
                #EXT-X-STREAM-INF:BANDWIDTH=3600000
                high/index.m3u8
                """,
            ["https://ruv.is/stream/low/index.m3u8"] = "#EXTM3U\n#EXTINF:4.0,\nsegment001.ts\n",
            ["https://ruv.is/stream/high/index.m3u8"] = MediaPlaylist,
        });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBe(23.52);
        handler.HeadRequests.ShouldBe(0);
    }

    [Fact]
    public async Task VariantOnAnotherHost_ReturnsNull()
    {
        // Arrange
        using PlaylistHandler handler = new(new()
        {
            [PlaylistUri.AbsoluteUri] = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\nhttps://evil.example/index.m3u8\n",
            ["https://evil.example/index.m3u8"] = MediaPlaylist,
        });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task PlaylistWithoutSegments_ReturnsNull()
    {
        // Arrange
        using PlaylistHandler handler = new(new() { [PlaylistUri.AbsoluteUri] = "#EXTM3U\n#EXT-X-ENDLIST\n" });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task UnreachablePlaylist_ReturnsNullAndLogsWarning()
    {
        // Arrange
        using PlaylistHandler handler = new(new());
        RecordingLogger<RuvStreamInspector> logger = new();
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, logger);
        handler.Throw = true;

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task CallerCancelled_Throws()
    {
        // Arrange
        using PlaylistHandler handler = new(new() { [PlaylistUri.AbsoluteUri] = MediaPlaylist });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(() => sut.ReadStreamDurationAsync(PlaylistUri, cts.Token));
    }

    [Fact]
    public async Task VariantRequestFails_ReturnsNull()
    {
        // Arrange
        using PlaylistHandler handler = new(new()
        {
            [PlaylistUri.AbsoluteUri] = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\nmissing/index.m3u8\n",
        });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task PlaylistRequestFails_ReturnsNull()
    {
        // Arrange
        using PlaylistHandler handler = new([]);
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task MixedSegmentLengthFormats_AreSummed()
    {
        // Arrange
        using PlaylistHandler handler = new(new()
        {
            [PlaylistUri.AbsoluteUri] = "#EXTM3U\n#EXTINF:10,\na.ts\n#EXTINF:9.500,\nb.ts\n#EXTINF:10.123,\nc.ts\n",
        });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().ShouldBe(29.623, tolerance: 0.001);
    }

    [Fact]
    public async Task SegmentsWithoutLengths_ReturnZero()
    {
        // Arrange
        using PlaylistHandler handler = new(new()
        {
            [PlaylistUri.AbsoluteUri] = "#EXTM3U\na.ts\nb.ts\n",
        });
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBe(0);
    }

    [Fact]
    public async Task HttpClientTimeout_ReturnsNullAndLogsWarning()
    {
        // Arrange
        using PlaylistHandler handler = new(new()) { TimeOut = true };
        using HttpClient httpClient = new(handler, disposeHandler: false);
        RecordingLogger<RuvStreamInspector> logger = new();
        RuvStreamInspector sut = new(httpClient, logger);

        // Act
        double? result = await sut.ReadStreamDurationAsync(PlaylistUri, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    private sealed class PlaylistHandler(Dictionary<string, string> playlists) : HttpMessageHandler
    {
        public int HeadRequests { get; private set; }

        public bool Throw { get; set; }

        public bool TimeOut { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Throw)
            {
                throw new HttpRequestException("unreachable");
            }

            if (TimeOut)
            {
                throw new TaskCanceledException("timeout");
            }

            if (request.Method == HttpMethod.Head)
            {
                HeadRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            return Task.FromResult(playlists.TryGetValue(request.RequestUri!.AbsoluteUri, out string? body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
