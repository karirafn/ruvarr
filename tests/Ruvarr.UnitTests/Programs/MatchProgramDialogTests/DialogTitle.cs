using Bunit;

using Microsoft.JSInterop;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchProgramDialogTests;

public sealed class DialogTitle : BunitContext
{
    public DialogTitle()
    {
        IRequestHandler<MatchProgramCommand> matchHandler = Substitute.For<IRequestHandler<MatchProgramCommand>>();
        matchHandler
            .Handle(Arg.Any<MatchProgramCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        Services.AddTransient(_ => matchHandler);

        IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>> searchHandler =
            Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>();
        searchHandler
            .Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<TvdbSeriesSuggestion>)[]);
        Services.AddTransient(_ => searchHandler);

        Services.AddSingleton(Substitute.For<IJSRuntime>());
    }

    [Fact]
    public async Task NamesTheProgramForAnUnmatchedProgram()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = Render<MatchProgramDialog>();

        // Act
        await cut.Instance.OpenAsync(ruvId: 1, programName: "Test Program", tvdb: TvdbMatchInput.For("Test Program", null, null, null));

        // Assert
        cut.Find("h2").TextContent.ShouldBe("Match \"Test Program\" to a TVDB series");
    }

    [Fact]
    public async Task NamesTheProgramForAMatchedProgram()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = Render<MatchProgramDialog>();

        // Act
        await cut.Instance.OpenAsync(ruvId: 1, programName: "Test Program", tvdb: TvdbMatchInput.For("Test Program", null, 12345, "Current Series"));

        // Assert
        cut.Find("h2").TextContent.ShouldBe("Match \"Test Program\" to a TVDB series");
    }
}
