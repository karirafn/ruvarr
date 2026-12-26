using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class ProductionYear
{
    [Theory]
    [InlineData("Bandarísk mynd frá 1994.", 1994)]
    [InlineData("Mynd frá árinu 2023 um líf.", 2023)]
    [InlineData("A film from 1941", 1941)]
    [InlineData("FRÁ 2006", 2006)]
    [InlineData("frá 1994 og frá 2001", 1994)]
    public void ReadsTheFirstStatedYear(string description, int expected) =>
        Program(description).ProductionYear.ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("Engin ártal")]
    [InlineData("frá 1799")]
    [InlineData("frá 2100")]
    [InlineData("frá 12345")]
    [InlineData("frá 1799 og frá 2001")]
    [InlineData("afrá 1994")]
    public void IsNull_WhenNoValidYearIsStated(string? description) =>
        Program(description).ProductionYear.ShouldBeNull();

    private static RuvProgram Program(string? description) =>
        new RuvProgramBuilder().WithDescription(description).Build();
}
