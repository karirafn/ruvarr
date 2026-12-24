using System.Net;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv;

public sealed class RuvStreamInspectorReadStreamFormatTests
{
    private static readonly Uri PlaylistUri = new("https://ruv.is/stream/index.m3u8");

    private static async Task<StreamFormat> ReadAsync(string playlist)
    {
        using StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(playlist) });
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        return await sut.ReadStreamFormatAsync(PlaylistUri, CancellationToken.None);
    }

    [Fact]
    public async Task ReadsResolutionAndCodec_FromTheOnlyVariant()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=3600000,CODECS="avc1.640028,mp4a.40.2",RESOLUTION=1920x1080
            high/index.m3u8
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ResolutionTag.ShouldBe("1080p"),
            () => result.CodecTag.ShouldBe("H.264"));
    }

    [Fact]
    public async Task UsesTheHighestResolutionVariant_WhenItIsNotTheHighestBandwidth()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=9000000,CODECS="avc1.4d401f,mp4a.40.2",RESOLUTION=1280x720
            mid/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3600000,CODECS="hvc1.1.6.L120.90,mp4a.40.2",RESOLUTION=1920x1080
            high/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=800000,CODECS="avc1.42c01e,mp4a.40.2",RESOLUTION=640x360
            low/index.m3u8
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ResolutionTag.ShouldBe("1080p"),
            () => result.CodecTag.ShouldBe("H.265"));
    }

    [Fact]
    public async Task OnATie_UsesTheFirstVariantWithAKnownVideoCodec()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=3000000,CODECS="vp09.00.40.08",RESOLUTION=1920x1080
            vp9/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3600000,CODECS="hvc1.1.6.L120.90",RESOLUTION=1920x1080
            hevc/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3800000,CODECS="avc1.640028",RESOLUTION=1920x1080
            avc/index.m3u8
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.CodecTag.ShouldBe("H.265");
    }

    [Fact]
    public async Task LeavesOutTheCodec_WhenTheChosenVariantHasNoCodecs()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=800000,CODECS="avc1.42c01e",RESOLUTION=640x360
            low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3600000,RESOLUTION=1920x1080
            high/index.m3u8
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ResolutionTag.ShouldBe("1080p"),
            () => result.CodecTag.ShouldBeNull());
    }

    [Fact]
    public async Task IgnoresVariantsWithoutResolution_WhenAnotherHasOne()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=9000000,CODECS="hvc1.1.6.L120.90"
            unknown/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=800000,CODECS="avc1.42c01e",RESOLUTION=852x480
            low/index.m3u8
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ResolutionTag.ShouldBe("480p"),
            () => result.CodecTag.ShouldBe("H.264"));
    }

    [Fact]
    public async Task LeavesOutTheResolution_AndTakesTheFirstKnownCodec_WhenNoVariantHasResolution()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=9000000,CODECS="mp4a.40.2"
            audio/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3600000,CODECS="avc1.640028,mp4a.40.2"
            high/index.m3u8
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ResolutionTag.ShouldBeNull(),
            () => result.CodecTag.ShouldBe("H.264"));
    }

    [Fact]
    public async Task ReturnsUnknown_WhenThePlaylistHasNoVariants()
    {
        // Arrange
        string playlist = """
            #EXTM3U
            #EXT-X-TARGETDURATION:10
            #EXTINF:10.0,
            segment001.ts
            #EXT-X-ENDLIST
            """;

        // Act
        StreamFormat result = await ReadAsync(playlist);

        // Assert
        result.ShouldBe(StreamFormat.Unknown);
    }

    [Fact]
    public async Task ReturnsUnknown_WhenThePlaylistRequestFails()
    {
        // Arrange
        using StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamFormat result = await sut.ReadStreamFormatAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBe(StreamFormat.Unknown);
    }

    [Fact]
    public async Task ReturnsUnknownAndLogsWarning_WhenTheRequestThrows()
    {
        // Arrange
        using StubHandler handler = new(_ => throw new HttpRequestException("boom"));
        using HttpClient httpClient = new(handler);
        RecordingLogger<RuvStreamInspector> logger = new();
        RuvStreamInspector sut = new(httpClient, logger);

        // Act
        StreamFormat result = await sut.ReadStreamFormatAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBe(StreamFormat.Unknown);
        (LogLevel Level, string Message) entry = logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldContain(PlaylistUri.AbsoluteUri);
    }

    [Fact]
    public async Task ReturnsUnknown_WhenHttpClientTimesOutWithoutCallerCancellation()
    {
        // Arrange
        using StubHandler handler = new(_ => throw new TaskCanceledException("timeout"));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);

        // Act
        StreamFormat result = await sut.ReadStreamFormatAsync(PlaylistUri, CancellationToken.None);

        // Assert
        result.ShouldBe(StreamFormat.Unknown);
    }

    [Fact]
    public async Task Throws_WhenCallerTokenIsCancelled()
    {
        // Arrange
        using StubHandler handler = new(ct => throw new OperationCanceledException(ct));
        using HttpClient httpClient = new(handler);
        RuvStreamInspector sut = new(httpClient, NullLogger<RuvStreamInspector>.Instance);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        // Act
        Func<Task> act = () => sut.ReadStreamFormatAsync(PlaylistUri, cts.Token);

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(act);
    }

    private sealed class StubHandler(Func<CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(respond(cancellationToken));
    }
}
