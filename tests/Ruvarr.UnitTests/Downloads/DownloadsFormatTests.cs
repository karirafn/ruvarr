using Ruvarr.Downloads;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads;

public sealed class DownloadsFormatTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    [Theory]
    [InlineData(0.2, "1 s left")]
    [InlineData(19.1, "20 s left")]
    [InlineData(59.9, "60 s left")]
    [InlineData(60, "1 min left")]
    [InlineData(61, "2 min left")]
    [InlineData(3600, "60 min left")]
    public void FormatTimeLeft_ShowsSecondsUnderAMinute_AndWholeMinutesAbove(double seconds, string expected) =>
        DownloadsFormat.FormatTimeLeft(TimeSpan.FromSeconds(seconds)).ShouldBe(expected);

    [Theory]
    [InlineData(46, "46 min")]
    [InlineData(60, "1 h")]
    [InlineData(74, "1 h 14 min")]
    [InlineData(300, "5 h")]
    [InlineData(0.4, "1 min")]
    public void FormatLength_ShowsHoursAndMinutes(double minutes, string expected) =>
        DownloadsFormat.FormatLength(TimeSpan.FromMinutes(minutes)).ShouldBe(expected);

    [Fact]
    public void FormatLength_ShowsNothing_WhenTheLengthIsUnknown() =>
        DownloadsFormat.FormatLength(TimeSpan.Zero).ShouldBeNull();

    [Theory]
    [InlineData(0, "Expires today")]
    [InlineData(1, "Expires tomorrow")]
    [InlineData(3, "Expires in 3 days")]
    public void FormatExpiry_StartsWithACapital(int days, string expected) =>
        DownloadsFormat.FormatExpiry(Today.AddDays(days), Today).ShouldBe(expected);

    [Fact]
    public void FormatExpiry_ShowsNothing_WhenRuvGivesNoDate() =>
        DownloadsFormat.FormatExpiry(null, Today).ShouldBeNull();

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void ExpiresSoon_ByTomorrow(int days, bool expected) =>
        DownloadsFormat.ExpiresSoon(Today.AddDays(days), Today).ShouldBe(expected);

    [Fact]
    public void ExpiresSoon_IsFalse_WithoutADate() =>
        DownloadsFormat.ExpiresSoon(null, Today).ShouldBeFalse();

    [Theory]
    [InlineData(46, 300, "0.1533")]
    [InlineData(300, 300, "1")]
    [InlineData(0, 300, "0")]
    public void LengthShare_IsTheLengthOverTheLongest(double minutes, double longestMinutes, string expected) =>
        DownloadsFormat.LengthShare(TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(longestMinutes)).ShouldBe(expected);

    [Fact]
    public void LengthShare_IsZero_WhenNoItemHasALength() =>
        DownloadsFormat.LengthShare(TimeSpan.Zero, TimeSpan.Zero).ShouldBe("0");
}
