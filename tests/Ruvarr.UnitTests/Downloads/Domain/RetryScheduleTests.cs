using Ruvarr.Downloads.Domain;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain;

public sealed class RetryScheduleTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 24)]
    [InlineData(5, 168)]
    public void ComputeNextRetry_ReturnsCorrectRung(int retryCount, int expectedHours)
    {
        // Arrange
        DateTime before = DateTime.UtcNow;

        // Act
        DateTime result = RetrySchedule.ComputeNextRetry(retryCount, null);

        // Assert
        result.ShouldBeInRange(
            before.AddHours(expectedHours),
            DateTime.UtcNow.AddHours(expectedHours));
    }

    [Fact]
    public void ComputeNextRetry_ReturnsSameAsMaxRung_ForCountBeyondMax()
    {
        // Arrange — any count > 4 falls into the _ arm (7 days)
        DateTime before = DateTime.UtcNow;

        // Act
        DateTime result = RetrySchedule.ComputeNextRetry(RetrySchedule.MaxRetries + 1, null);

        // Assert
        result.ShouldBeInRange(
            before.AddDays(7),
            DateTime.UtcNow.AddDays(7));
    }

    private static DateTime StartOf(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static DateTime Halfway(DateTime from, DateTime to) => from + ((to - from) / 2);

    [Fact]
    public void ComputeNextRetry_ReturnsHalfwayToExpiry_WhenNormalRetryFallsAfterStartOfExpiryDate()
    {
        // Arrange — the 7-day rung lands after an expiry date 3 days away
        DateOnly expiryDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        DateTime start = StartOf(expiryDate);
        DateTime before = DateTime.UtcNow;

        // Act
        DateTime result = RetrySchedule.ComputeNextRetry(5, expiryDate);

        // Assert
        result.ShouldBeInRange(Halfway(before, start), Halfway(DateTime.UtcNow, start));
    }

    [Fact]
    public void ComputeNextRetry_FollowsNormalSchedule_WhenNormalRetryFallsBeforeExpiryDate()
    {
        // Arrange — the 1-hour rung lands well before an expiry date 3 days away
        DateOnly expiryDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        DateTime before = DateTime.UtcNow;

        // Act
        DateTime result = RetrySchedule.ComputeNextRetry(1, expiryDate);

        // Assert
        result.ShouldBeInRange(before.AddHours(1), DateTime.UtcNow.AddHours(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void ComputeNextRetry_FollowsNormalSchedule_WhenExpiryDateIsReached(int daysFromToday)
    {
        // Arrange
        DateOnly expiryDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(daysFromToday);
        DateTime before = DateTime.UtcNow;

        // Act
        DateTime result = RetrySchedule.ComputeNextRetry(5, expiryDate);

        // Assert
        result.ShouldBeInRange(before.AddDays(7), DateTime.UtcNow.AddDays(7));
    }

    [Fact]
    public void ComputeNextRetry_FollowsNormalSchedule_WhenThereIsNoExpiryDate()
    {
        // Arrange
        DateTime before = DateTime.UtcNow;

        // Act
        DateTime result = RetrySchedule.ComputeNextRetry(5, null);

        // Assert
        result.ShouldBeInRange(before.AddDays(7), DateTime.UtcNow.AddDays(7));
    }

    [Fact]
    public void MaxRetries_IsFive()
    {
        // Assert
        RetrySchedule.MaxRetries.ShouldBe(5);
    }
}
