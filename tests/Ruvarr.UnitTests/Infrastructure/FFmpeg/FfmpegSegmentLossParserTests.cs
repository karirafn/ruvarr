using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg;

public sealed class FfmpegSegmentLossParserTests
{
    [Theory]
    [InlineData("[hls @ 0x5e6c5c07f340] Segment 6 of playlist 0 failed too many times, skipping")]
    [InlineData("[hls @ 0x5d5839949340] Segment 10 of playlist 0 failed too many times, skipping")]
    [InlineData("[http @ 0x7f5f64019c00] Stream ends prematurely at 46874, should be 140624")]
    public void SegmentLossLine_ReturnsTrue(string line) =>
        FfmpegSegmentLossParser.IsSegmentLoss(line).ShouldBeTrue();

    [Theory]
    [InlineData("[aac @ 0x55d0c8e3a100] Packet corrupt (stream = 1, dts = 123).")]
    [InlineData("frame=  100 fps=0.0 q=-1.0 size=     512kB time=00:00:05.00 bitrate= 838.9kbits/s speed=10x")]
    [InlineData("")]
    public void OtherLine_ReturnsFalse(string line) =>
        FfmpegSegmentLossParser.IsSegmentLoss(line).ShouldBeFalse();
}
