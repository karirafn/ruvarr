using Ruvarr.Dashboard;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard;

public sealed class DashboardFormatTests
{
    private static readonly DateOnly Today = new(2026, 12, 17);

    [Theory]
    [InlineData(2026, 12, 17, "Today")]
    [InlineData(2026, 12, 16, "Yesterday")]
    [InlineData(2026, 12, 15, "Tuesday 15 December")]
    [InlineData(2026, 12, 11, "Friday 11 December")]
    public void FormatDayHeader_NamesTodayAndYesterday_ThenWeekdayDayMonth(int year, int month, int day, string expected)
    {
        // Act
        string header = DashboardFormat.FormatDayHeader(new DateOnly(year, month, day), Today);

        // Assert
        header.ShouldBe(expected);
    }

    [Fact]
    public void LocalDate_UsesTheGivenZone_NotUtc()
    {
        // Arrange
        DateTimeOffset lateUtc = new(2026, 12, 16, 23, 30, 0, TimeSpan.Zero);
        TimeZoneInfo plusTwo = TimeZoneInfo.CreateCustomTimeZone("plus-two", TimeSpan.FromHours(2), "plus-two", "plus-two");

        // Act
        DateOnly date = DashboardFormat.LocalDate(lateUtc, plusTwo);

        // Assert
        date.ShouldBe(new DateOnly(2026, 12, 17));
    }

    [Fact]
    public void FormatClock_ShowsLocalHoursAndMinutes()
    {
        // Arrange
        TimeZoneInfo plusOne = TimeZoneInfo.CreateCustomTimeZone("plus-one", TimeSpan.FromHours(1), "plus-one", "plus-one");

        // Act
        string clock = DashboardFormat.FormatClock(new DateTime(2026, 12, 17, 13, 20, 0, DateTimeKind.Utc), plusOne);

        // Assert
        clock.ShouldBe("14:20");
    }
}
