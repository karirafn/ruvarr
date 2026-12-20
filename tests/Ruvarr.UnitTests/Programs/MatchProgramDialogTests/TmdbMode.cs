using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.MatchProgramToTmdb;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.SearchTmdbMovies;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchProgramDialogTests;

public sealed class TmdbMode : BunitContext
{
    private const int RuvId = 37530;

    private static readonly TmdbMovieSuggestion Jungle1967 = new(9325, "The Jungle Book", 1967, 78, new Uri("https://image.tmdb.org/t/p/w92/a.jpg"));
    private static readonly TmdbMovieSuggestion Jungle2016 = new(278927, "The Jungle Book", 2016, 106, null);
    private static readonly TmdbMovieSuggestion Jungle1994 = new(10144, "The Jungle Book", 1994, 111, null);

    private readonly IRequestHandler<MatchProgramToTmdbCommand> _tmdbMatch = Substitute.For<IRequestHandler<MatchProgramToTmdbCommand>>();
    private readonly IRequestHandler<MatchProgramCommand> _tvdbMatch = Substitute.For<IRequestHandler<MatchProgramCommand>>();
    private readonly IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>> _tmdbSearch =
        Substitute.For<IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>>>();
    private readonly IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>> _tvdbSearch =
        Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>();

    public TmdbMode()
    {
        _tmdbMatch.Handle(Arg.Any<MatchProgramToTmdbCommand>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        _tvdbMatch.Handle(Arg.Any<MatchProgramCommand>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        _tmdbSearch.Handle(Arg.Any<SearchTmdbMoviesQuery>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<TmdbMovieSuggestion>)[Jungle1967, Jungle2016, Jungle1994]);
        _tvdbSearch.Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<TvdbSeriesSuggestion>)[]);
        Services.AddTransient(_ => _tmdbMatch);
        Services.AddTransient(_ => _tvdbMatch);
        Services.AddTransient(_ => _tmdbSearch);
        Services.AddTransient(_ => _tvdbSearch);
        Services.AddSingleton(Substitute.For<IJSRuntime>());
    }

    private static ProgramSummary Program(bool isMovieCandidate, bool isMovieMatch, int? tmdbMovieId = null, string? foreignName = "The Jungle Book", int? ruvRuntimeMinutes = 75) => new(
        Channel: "RÚV",
        ProgramName: "Skógarlíf",
        ProgramRuvId: RuvId,
        IsMonitored: false,
        HasMissingEpisodes: false,
        SeriesName: null,
        TvdbUrl: null,
        TvdbSeriesId: null,
        RuvUrl: null,
        EpisodeMatchStatus: EpisodeMatchStatus.NoneMatched,
        ImageUrl: null,
        IsMovieMatch: isMovieMatch,
        Description: null,
        EpisodeCount: 1,
        ManualSeasons: [],
        ParsedSeasonToken: null,
        ParsedSeasonNumber: null,
        IsMovieCandidate: isMovieCandidate,
        ForeignName: foreignName,
        RuvRuntimeMinutes: ruvRuntimeMinutes,
        TmdbMovieId: tmdbMovieId);

    private async Task<IRenderedComponent<MatchProgramDialog>> OpenAsync(ProgramSummary program)
    {
        IRenderedComponent<MatchProgramDialog> cut = Render<MatchProgramDialog>();
        await cut.Instance.OpenAsync(program.ProgramRuvId, program.TvdbSeriesId, program.ProgramName, program.IsMovieMatch, TmdbMatchInput.For(program));
        return cut;
    }

    [Fact]
    public async Task TitlesTheDialogAsAMovieMatchForAMovieCandidate()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));

        // Assert
        cut.Find("h2").TextContent.ShouldBe("Match \"Skógarlíf\" to a movie");
    }

    [Fact]
    public async Task SearchesTmdbWithTheForeignName()
    {
        // Act
        await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));

        // Assert
        await _tmdbSearch.Received(1).Handle(new SearchTmdbMoviesQuery("The Jungle Book"), Arg.Any<CancellationToken>());
        await _tvdbSearch.DidNotReceive().Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesTmdbWithTheRuvNameWhenThereIsNoForeignName()
    {
        // Act
        await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false, foreignName: null));

        // Assert
        await _tmdbSearch.Received(1).Handle(new SearchTmdbMoviesQuery("Skógarlíf"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesTmdbForAProgramHoldingATmdbMatch()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: false, isMovieMatch: true, tmdbMovieId: 278927));

        // Assert
        cut.Find("h2").TextContent.ShouldBe("Match \"Skógarlíf\" to a movie");
        await _tmdbSearch.Received(1).Handle(Arg.Any<SearchTmdbMoviesQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesTvdbForAProgramThatIsNeitherCandidateNorMatched()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: false, isMovieMatch: false));

        // Assert
        cut.Find("h2").TextContent.ShouldBe("Match to TVDB");
        await _tmdbSearch.DidNotReceive().Handle(Arg.Any<SearchTmdbMoviesQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShowsTheRuvRuntime()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));

        // Assert
        cut.Find(".ruv-runtime").TextContent.ShouldBe("RÚV runtime 75 min");
    }

    [Fact]
    public async Task OmitsTheRuvRuntimeWhenNoEpisodeIsSynced()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false, ruvRuntimeMinutes: null));

        // Assert
        cut.FindAll(".ruv-runtime").ShouldBeEmpty();
    }

    [Fact]
    public async Task ShowsPosterTitleYearAndRuntimeForEachRow()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));

        // Assert
        IReadOnlyList<AngleSharp.Dom.IElement> rows = cut.FindAll(".suggestion-item--movie");
        rows.Count.ShouldBe(3);
        rows[0].QuerySelector("img.suggestion-poster")!.GetAttribute("src").ShouldBe("https://image.tmdb.org/t/p/w92/a.jpg");
        rows[0].QuerySelector(".suggestion-name")!.TextContent.ShouldBe("The Jungle Book");
        rows[1].QuerySelector(".suggestion-meta")!.TextContent.ShouldBe("2016 · 106 min · TMDB 278927");
    }

    [Fact]
    public async Task MarksAndPreselectsTheOneRowWithinTheRuntimeWindow()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));

        // Assert
        AngleSharp.Dom.IElement selected = cut.Find(".suggestion-item--selected");
        selected.QuerySelector(".suggestion-meta")!.TextContent.ShouldBe("1967 · 78 min · within ±10 % · TMDB 9325");
    }

    [Fact]
    public async Task PreselectsNothingWhenSeveralRowsAreWithinTheRuntimeWindow()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false, ruvRuntimeMinutes: 108));

        // Assert
        cut.FindAll(".suggestion-item--selected").ShouldBeEmpty();
        cut.FindAll(".suggestion-meta").Count(x => x.TextContent.Contains("within", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public async Task MarksTheCurrentMovieAndDisablesMatchWhileItIsSelected()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: true, tmdbMovieId: 9325));

        // Assert
        cut.Find(".suggestion-item--selected .suggestion-meta").TextContent.ShouldContain("current");
        cut.Find("button.dialog-button--primary").HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task MatchesTheChosenMovieThroughTheTmdbCommand()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: true, tmdbMovieId: 9325));
        await cut.FindAll(".suggestion-item--movie")[1].ClickAsync(new MouseEventArgs());

        // Act
        await cut.Find("button.dialog-button--primary").ClickAsync(new MouseEventArgs());

        // Assert
        await _tmdbMatch.Received(1).Handle(new MatchProgramToTmdbCommand(RuvId, 278927), Arg.Any<CancellationToken>());
        await _tvdbMatch.DidNotReceive().Handle(Arg.Any<MatchProgramCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShowsTheCommandErrorInTheDialog()
    {
        // Arrange
        _tmdbMatch.Handle(Arg.Any<MatchProgramToTmdbCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(new RuvarrError("Tmdb.Test", "TMDB says no.")));
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));

        // Act
        await cut.Find("button.dialog-button--primary").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find(".dialog-error").TextContent.ShouldBe("TMDB says no.");
    }

    [Fact]
    public async Task SearchesAgainWithTheEditedText()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(Program(isMovieCandidate: true, isMovieMatch: false));
        await cut.Find("input[aria-label='Search TMDB']").InputAsync(new ChangeEventArgs { Value = "Jungle Book" });

        // Act
        await cut.Find("input[aria-label='Search TMDB']").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        // Assert
        await _tmdbSearch.Received(1).Handle(new SearchTmdbMoviesQuery("Jungle Book"), Arg.Any<CancellationToken>());
    }
}
