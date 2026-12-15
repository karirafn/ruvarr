using System.Diagnostics.CodeAnalysis;
using System.Net;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv;

public sealed class RuvStreamInspectorTests
{
    private const long SegmentContentLength = 500_000;

    private static readonly Uri PlaylistUri = new("https://ruv.is/stream/index.m3u8");

    [Fact]
    public async Task ReturnsCorrectEstimate_WhenPlaylistHasMultipleSegments()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            #EXTINF:10.0,
            segment001.ts
            #EXTINF:10.0,
            segment002.ts
            #EXTINF:10.0,
            segment003.ts
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        result.EstimatedBytes.ShouldBe(3 * SegmentContentLength);
        result.TotalDurationSeconds.ShouldBe(30.0);
    }

    [Fact]
    public async Task PicksHighestBandwidthVariant_WhenPlaylistIsMaster()
    {
        // Arrange
        string masterPlaylist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=3600000,CODECS="avc1",RESOLUTION=1920x1080
            high/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=800000,CODECS="avc1",RESOLUTION=640x360
            low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=1400000,CODECS="avc1",RESOLUTION=1280x720
            mid/index.m3u8
            """;

        string mediaPlaylist = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            #EXTINF:10.0,
            segment001.ts
            #EXTINF:10.0,
            segment002.ts
            #EXTINF:10.0,
            segment003.ts
            #EXTINF:10.0,
            segment004.ts
            #EXT-X-ENDLIST
            """;

        Dictionary<string, HttpResponseMessage> getResponses = new()
        {
            [PlaylistUri.AbsoluteUri] = new(HttpStatusCode.OK) { Content = new StringContent(masterPlaylist) },
            ["https://ruv.is/stream/high/index.m3u8"] = new(HttpStatusCode.OK) { Content = new StringContent(mediaPlaylist) }
        };

        using MultiGetStubHandler handler = new(getResponses, _ => CreateHeadResponse(SegmentContentLength));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        result.EstimatedBytes.ShouldBe(4 * SegmentContentLength);
        result.TotalDurationSeconds.ShouldBe(40.0);
    }

    [Fact]
    public async Task ReturnsNull_WhenMasterVariantPointsToDifferentHost()
    {
        // Arrange
        string masterPlaylist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=800000
            https://evil.com/low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=1400000
            https://evil.com/high/index.m3u8
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(masterPlaylist, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNull_WhenMasterVariantFetchFails()
    {
        // Arrange
        string masterPlaylist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=800000
            low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=1400000
            high/index.m3u8
            """;

        Dictionary<string, HttpResponseMessage> getResponses = new()
        {
            [PlaylistUri.AbsoluteUri] = new(HttpStatusCode.OK) { Content = new StringContent(masterPlaylist) },
            ["https://ruv.is/stream/high/index.m3u8"] = new(HttpStatusCode.InternalServerError)
        };

        using MultiGetStubHandler handler = new(getResponses, _ => CreateHeadResponse(SegmentContentLength));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNull_WhenPlaylistHasOnlyCommentsAndEmptyLines()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10

            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNull_WhenHeadResponseMissingContentLength()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXTINF:10.0,
            segment001.ts
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, contentLength: null);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNull_WhenGetFails()
    {
        // Arrange
        using HttpResponseMessage getResponse = new(HttpStatusCode.InternalServerError);
        using StubHandler handler = new(getResponse, headResponseFactory: () => new(HttpStatusCode.OK));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsNull_WhenHeadThrows()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXTINF:10.0,
            segment001.ts
            #EXT-X-ENDLIST
            """;

        using HttpResponseMessage getResponse = new(HttpStatusCode.OK) { Content = new StringContent(m3u8) };
        using StubHandler handler = new(getResponse, headResponseFactory: null);
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task ResolvesRelativeSegmentUrls()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXTINF:10.0,
            ../segments/segment001.ts
            #EXTINF:10.0,
            ../segments/segment002.ts
            #EXT-X-ENDLIST
            """;

        Uri playlistUri = new("https://ruv.is/stream/hls/index.m3u8");
        List<Uri> capturedHeadUris = [];

        using HttpResponseMessage getResponse = new(HttpStatusCode.OK) { Content = new StringContent(m3u8) };
        using StubHandler handler = new(getResponse,
            headResponseFactory: () => CreateHeadResponse(SegmentContentLength),
            onHead: uri => capturedHeadUris.Add(uri));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(playlistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        result.EstimatedBytes.ShouldBe(2 * SegmentContentLength);
        result.TotalDurationSeconds.ShouldBe(20.0);
        capturedHeadUris.Count.ShouldBe(2);
        capturedHeadUris[0].AbsolutePath.ShouldBe("/stream/segments/segment001.ts");
        capturedHeadUris[1].AbsolutePath.ShouldBe("/stream/segments/segment002.ts");
    }

    [Fact]
    public async Task EstimatesSize_UsingFirstSegmentTimesCountMinusOnePlusLastSegment()
    {
        // Arrange
        const long firstSegmentSize = 1_000_000;
        const long lastSegmentSize = 400_000;

        string m3u8 = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            #EXTINF:10.0,
            segment001.ts
            #EXTINF:10.0,
            segment002.ts
            #EXTINF:10.0,
            segment003.ts
            #EXTINF:10.0,
            segment004.ts
            #EXTINF:10.0,
            segment005.ts
            #EXTINF:10.0,
            segment006.ts
            #EXTINF:10.0,
            segment007.ts
            #EXTINF:10.0,
            segment008.ts
            #EXTINF:10.0,
            segment009.ts
            #EXTINF:5.0,
            segment010.ts
            #EXT-X-ENDLIST
            """;

        Dictionary<string, long> segmentSizesByName = new()
        {
            ["segment001.ts"] = firstSegmentSize,
            ["segment010.ts"] = lastSegmentSize
        };

        using HttpResponseMessage getResponse = new(HttpStatusCode.OK) { Content = new StringContent(m3u8) };
        using StubHandler handler = new(getResponse, headResponseByUri: uri =>
        {
            string filename = uri.Segments[^1];
            return segmentSizesByName.TryGetValue(filename, out long size)
                ? CreateHeadResponse(size)
                : CreateHeadResponse(SegmentContentLength);
        });
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        long expected = (firstSegmentSize * 9) + lastSegmentSize;
        result.EstimatedBytes.ShouldBe(expected);
        result.TotalDurationSeconds.ShouldBe(95.0);
    }

    [Fact]
    public async Task ReturnsSingleSegmentSize_WhenPlaylistHasOneSegment()
    {
        // Arrange
        const long singleSegmentSize = 750_000;

        string m3u8 = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            #EXTINF:8.5,
            segment001.ts
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, singleSegmentSize);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        result.EstimatedBytes.ShouldBe(singleSegmentSize);
        result.TotalDurationSeconds.ShouldBe(8.5);
    }

    [Fact]
    public async Task ReturnsNull_WhenLastSegmentPointsToDifferentHost()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXTINF:10.0,
            segment001.ts
            #EXTINF:10.0,
            https://evil.com/segment002.ts
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task SumsDuration_WhenExtInfLinesHaveMixedFormats()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            #EXTINF:10,
            segment001.ts
            #EXTINF:9.500,
            segment002.ts
            #EXTINF:10.123,
            segment003.ts
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        result.TotalDurationSeconds.ShouldBe(29.623, tolerance: 0.001);
    }

    [Fact]
    public async Task ReturnsTotalDurationZero_WhenNoExtInfLines()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            segment001.ts
            segment002.ts
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        result.TotalDurationSeconds.ShouldBe(0);
    }

    [Fact]
    public async Task ReturnsNull_WhenSegmentPointsToDifferentHost()
    {
        // Arrange
        string m3u8 = """
            #EXTM3U
            #EXTINF:10.0,
            http://169.254.169.254/latest/meta-data
            #EXT-X-ENDLIST
            """;

        (RuvStreamInspector sut, IDisposable disposables) = CreateInspector(m3u8, SegmentContentLength);
        using IDisposable _ = disposables;

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task Throws_WhenCallerTokenIsCancelled()
    {
        // Arrange
        using ThrowingHandler handler = new(ct => throw new OperationCanceledException(ct));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        // Act
        Func<Task> act = () => sut.EstimateStreamSizeAsync(PlaylistUri, cts.Token);

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(act);
    }

    [Fact]
    public async Task ReturnsNullAndLogsWarning_WhenRequestFails()
    {
        // Arrange
        using ThrowingHandler handler = new(_ => throw new HttpRequestException("boom"));
        using HttpClient httpClient = new(handler);
        RecordingLogger<RuvStreamInspector> logger = new();
        RuvStreamInspector sut = new(httpClient, logger);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
        (LogLevel Level, string Message) entry = logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldContain(PlaylistUri.AbsoluteUri);
    }

    [Fact]
    public async Task ReturnsNullAndLogsWarning_WhenHttpClientTimesOutWithoutCallerCancellation()
    {
        // Arrange
        using ThrowingHandler handler = new(_ => throw new TaskCanceledException("timeout"));
        using HttpClient httpClient = new(handler);
        RecordingLogger<RuvStreamInspector> logger = new();
        RuvStreamInspector sut = new(httpClient, logger);

        // Act
        StreamSizeEstimate? result = await sut.EstimateStreamSizeAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    private sealed class ThrowingHandler(Func<CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(respond(cancellationToken));
    }

    [SuppressMessage("Reliability", "CA2000", Justification = "Disposables returned to caller via CompositeDisposable")]
    private static (RuvStreamInspector Sut, IDisposable Disposables) CreateInspector(
        string m3u8Content, long? contentLength)
    {
        HttpResponseMessage getResponse = new(HttpStatusCode.OK)
        {
            Content = new StringContent(m3u8Content)
        };

        StubHandler handler = new(getResponse, headResponseFactory: () => CreateHeadResponse(contentLength));
        HttpClient httpClient = new(handler);

        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);
        CompositeDisposable disposables = new(getResponse, handler, httpClient);

        return (sut, disposables);
    }

    private static HttpResponseMessage CreateHeadResponse(long? contentLength)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK);
        if (contentLength is not null)
        {
            response.Content = new StringContent("");
            response.Content.Headers.ContentLength = contentLength;
        }

        return response;
    }

    private sealed class CompositeDisposable(params IDisposable[] disposables) : IDisposable
    {
        public void Dispose()
        {
            foreach (IDisposable disposable in disposables)
            {
                disposable.Dispose();
            }
        }
    }

    private sealed class StubHandler(
        HttpResponseMessage getResponse,
        Func<HttpResponseMessage>? headResponseFactory = null,
        Func<Uri, HttpResponseMessage>? headResponseByUri = null,
        Action<Uri>? onHead = null) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(getResponse);
            }

            if (request.Method == HttpMethod.Head)
            {
                onHead?.Invoke(request.RequestUri!);

                if (headResponseByUri is not null)
                {
                    return Task.FromResult(headResponseByUri(request.RequestUri!));
                }

                return headResponseFactory is not null
                    ? Task.FromResult(headResponseFactory())
                    : throw new HttpRequestException("HEAD failed");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class MultiGetStubHandler(
        Dictionary<string, HttpResponseMessage> getResponses,
        Func<Uri, HttpResponseMessage> headResponseFactory,
        Action<Uri>? onHead = null) : DelegatingHandler
    {
        private static readonly HttpResponseMessage NotFoundResponse = new(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                string uri = request.RequestUri!.AbsoluteUri;
                return getResponses.TryGetValue(uri, out HttpResponseMessage? response)
                    ? Task.FromResult(response)
                    : Task.FromResult(NotFoundResponse);
            }

            if (request.Method == HttpMethod.Head)
            {
                onHead?.Invoke(request.RequestUri!);
                return Task.FromResult(headResponseFactory(request.RequestUri!));
            }

            return Task.FromResult(NotFoundResponse);
        }
    }
}
