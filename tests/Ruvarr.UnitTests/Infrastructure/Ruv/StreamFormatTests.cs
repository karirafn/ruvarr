using Ruvarr.Infrastructure.Ruv;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv;

public sealed class StreamFormatTests
{
    [Theory]
    [InlineData(3840, 2160, "2160p")]
    [InlineData(3200, 1, "2160p")]
    [InlineData(1, 2100, "2160p")]
    [InlineData(3199, 2099, "1080p")]
    [InlineData(1920, 1080, "1080p")]
    [InlineData(1920, 800, "1080p")]
    [InlineData(1800, 1, "1080p")]
    [InlineData(1, 1000, "1080p")]
    [InlineData(1799, 999, "720p")]
    [InlineData(1280, 720, "720p")]
    [InlineData(1200, 1, "720p")]
    [InlineData(1, 700, "720p")]
    [InlineData(1199, 699, "576p")]
    [InlineData(1024, 576, "576p")]
    [InlineData(1000, 1, "576p")]
    [InlineData(1, 560, "576p")]
    [InlineData(999, 559, "480p")]
    [InlineData(852, 480, "480p")]
    [InlineData(640, 360, "480p")]
    public void ResolutionTag_FollowsTheFirstMatchingRow(int width, int height, string expected)
    {
        // Act
        StreamFormat result = StreamFormat.FromVariant((width, height), codecs: null);

        // Assert
        result.ResolutionTag.ShouldBe(expected);
    }

    [Fact]
    public void ResolutionTag_IsNull_WhenResolutionIsUnknown()
    {
        // Act
        StreamFormat result = StreamFormat.FromVariant(resolution: null, codecs: "avc1.640028");

        // Assert
        result.ResolutionTag.ShouldBeNull();
    }

    [Theory]
    [InlineData("avc1.640028,mp4a.40.2", "H.264")]
    [InlineData("avc3.640028", "H.264")]
    [InlineData("mp4a.40.2,avc1.4d401f", "H.264")]
    [InlineData("mp4a.40.2, avc1.4d401f", "H.264")]
    [InlineData("hvc1.1.6.L120.90", "H.265")]
    [InlineData("hev1.1.6.L120.90,mp4a.40.2", "H.265")]
    public void CodecTag_NamesTheVideoCodec(string codecs, string expected)
    {
        // Act
        StreamFormat result = StreamFormat.FromVariant((1920, 1080), codecs);

        // Assert
        result.CodecTag.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mp4a.40.2")]
    [InlineData("vp09.00.10.08,mp4a.40.2")]
    [InlineData("av01.0.04M.08")]
    public void CodecTag_IsNull_WhenNoKnownVideoCodecIsListed(string? codecs)
    {
        // Act
        StreamFormat result = StreamFormat.FromVariant((1920, 1080), codecs);

        // Assert
        result.CodecTag.ShouldBeNull();
    }

    [Fact]
    public void Unknown_HasNoTags()
    {
        // Assert
        StreamFormat.Unknown.ShouldSatisfyAllConditions(
            () => StreamFormat.Unknown.ResolutionTag.ShouldBeNull(),
            () => StreamFormat.Unknown.CodecTag.ShouldBeNull());
    }

    [Fact]
    public void ResolutionRank_OrdersBandsFromLowestToHighest()
    {
        // Act
        int?[] ranks = [.. new[] { (640, 360), (1024, 576), (1280, 720), (1920, 1080), (3840, 2160) }
            .Select(r => StreamFormat.FromVariant(r, null).ResolutionRank)];

        // Assert
        ranks.ShouldBe([0, 1, 2, 3, 4]);
    }

    [Fact]
    public void ResolutionRank_UnknownResolution_IsNull() =>
        StreamFormat.FromVariant(null, "avc1.640028").ResolutionRank.ShouldBeNull();
}
