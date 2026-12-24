using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class ExpiryDate
{
    [Fact]
    public void Create_StoresExpiryDate()
    {
        // Act
        RuvEpisode result = new RuvEpisodeBuilder().WithExpiryDate(new DateOnly(2026, 12, 31)).Build();

        // Assert
        result.ExpiryDate.ShouldBe(new DateOnly(2026, 12, 31));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(12, 31)]
    public void Create_StoresYear9999AsNull(int month, int day)
    {
        // Act
        RuvEpisode result = new RuvEpisodeBuilder().WithExpiryDate(new DateOnly(9999, month, day)).Build();

        // Assert
        result.ExpiryDate.ShouldBeNull();
    }

    [Fact]
    public void UpdateExpiryDate_StoresNewDate()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().WithExpiryDate(new DateOnly(2026, 12, 31)).Build();

        // Act
        sut.UpdateExpiryDate(new DateOnly(2027, 1, 15));

        // Assert
        sut.ExpiryDate.ShouldBe(new DateOnly(2027, 1, 15));
    }

    [Fact]
    public void UpdateExpiryDate_StoresNull()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().WithExpiryDate(new DateOnly(2026, 12, 31)).Build();

        // Act
        sut.UpdateExpiryDate(null);

        // Assert
        sut.ExpiryDate.ShouldBeNull();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(12, 31)]
    public void UpdateExpiryDate_StoresYear9999AsNull(int month, int day)
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().WithExpiryDate(new DateOnly(2026, 12, 31)).Build();

        // Act
        sut.UpdateExpiryDate(new DateOnly(9999, month, day));

        // Assert
        sut.ExpiryDate.ShouldBeNull();
    }
}
