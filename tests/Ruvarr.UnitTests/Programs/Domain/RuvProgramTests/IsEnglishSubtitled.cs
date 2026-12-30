using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class IsEnglishSubtitled
{
    [Theory]
    [InlineData("Verbúðin (with English subtitles)", true)]
    [InlineData("Verbúðin - with English subtitles", true)]
    [InlineData("Verbúðin (With english Subtitles)", true)]
    [InlineData("Verbúðin", false)]
    [InlineData("English subtitles", false)]
    public void FollowsTheProgramName(string name, bool expected)
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithName(name).Build();

        // Act & Assert
        sut.IsEnglishSubtitled.ShouldBe(expected);
    }

    [Fact]
    public void IgnoresTheDescription()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithName("Verbúðin").WithDescription("Also with English subtitles").Build();

        // Act & Assert
        sut.IsEnglishSubtitled.ShouldBeFalse();
    }
}
