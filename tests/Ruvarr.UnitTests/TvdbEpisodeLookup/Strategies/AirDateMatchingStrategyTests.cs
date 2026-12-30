using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;
using Ruvarr.TvdbEpisodeLookup;
using Ruvarr.TvdbEpisodeLookup.Strategies;

using Shouldly;

namespace Ruvarr.UnitTests.TvdbEpisodeLookup.Strategies;

public sealed class AirDateMatchingStrategyTests
{
    private const int SeriesId = 1000;
    private const string OnTheDate = "2021-01-15";
    private const string AnotherDate = "2020-11-10";

    // Late in the evening, so a comparison of times instead of dates would fail.
    private static readonly DateTime FirstRun = new(2021, 1, 15, 21, 45, 0, DateTimeKind.Utc);

    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly RecordingLogger<AirDateMatchingStrategy> _logger = new();

    public AirDateMatchingStrategyTests() => NetworkIs("ruv");

    private void NetworkIs(string? slug) => _tvdb.GetSeriesNetworksAsync(SeriesId, Arg.Any<CancellationToken>())
        .Returns(new Result<SeriesNetworks>(new SeriesNetworks(slug is null ? null : new Company(slug), LatestNetwork: null)));

    private static RuvProgram Program(string name, params (string Title, DateTime FirstRun)[] episodes)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithName(name).WithMultipleEpisodes().Build();
        for (int i = 0; i < episodes.Length; i++)
        {
            program.TryAddEpisode($"ep{i:D4}", new Uri("http://test.com"), episodes[i].Title, "", episodes[i].FirstRun, TimeSpan.FromMinutes(30));
        }

        program.MatchTvdb(new TvdbSeriesBuilder().WithId(SeriesId).Build());
        return program;
    }

    private static Episode Aired(int id, int season, string? aired) =>
        new TvdbEpisodeDataBuilder().WithId(id).WithSeasonNumber(season).WithNumber(id % 100).WithAired(aired).Build();

    private Episode Titled(int id, int season, string islName, string aired)
    {
        _tvdb.GetEpisodeTranslationAsync(id, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeTranslation(islName, "", "isl", true));
        return new TvdbEpisodeDataBuilder()
            .WithId(id).WithSeasonNumber(season).WithNumber(id % 100).WithNameTranslations("isl").WithAired(aired).Build();
    }

    private async Task MatchAsync(RuvProgram program, params Episode[] tvdbEpisodes)
    {
        SeriesData seriesData = new TvdbSeriesDataBuilder().WithId(SeriesId).WithEpisodes(tvdbEpisodes).Build();
        await new AirDateMatchingStrategy(_tvdb, _logger).MatchAsync(
            new EpisodeMatchingContext(program, seriesData, SonarrStatuses.NotTracked),
            TestContext.Current.CancellationToken);
    }

    private void NetworkRequested(int times) =>
        _ = _tvdb.Received(times).GetSeriesNetworksAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task LinksTheEpisodeThatAiredOnTheFirstRunDateWithAutomaticOrigin()
    {
        // Arrange
        RuvProgram program = Program("Show", ("15.01.2021", FirstRun));

        // Act
        await MatchAsync(program, Aired(101, 1, AnotherDate), Aired(203, 2, OnTheDate));

        // Assert
        TvdbEpisode link = program.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem();
        (link.TvdbId, link.SeasonNumber, link.EpisodeNumber).ShouldBe((203, 2, 3));
        program.Episodes[0].MatchOrigin.ShouldBe(MatchOrigin.Automatic);
    }

    [Fact]
    public async Task LinksAProgramWithNumericDateTitlesAndAGenericTitleByFirstRunDate()
    {
        // Arrange: the second title has the wrong month
        RuvProgram program = Program(
            "Vikan með Gísla Marteini",
            ("15.01.2021", FirstRun),
            ("05.02.2021", new DateTime(2021, 3, 5, 21, 45, 0, DateTimeKind.Utc)),
            ("Þáttur 12 af 35", new DateTime(2020, 12, 4, 21, 45, 0, DateTimeKind.Utc)));

        // Act
        await MatchAsync(
            program,
            Titled(812, 8, "4. desember 2020", "2020-12-04"),
            Titled(813, 8, "15. janúar 2021", OnTheDate),
            Titled(816, 8, "5. febrúar 2021", "2021-02-05"),
            Titled(820, 8, "5. mars 2021", "2021-03-05"));

        // Assert
        program.Episodes.Select(x => x.TvdbEpisodes.ShouldHaveSingleItem().TvdbId).ShouldBe([813, 820, 812]);
        NetworkRequested(1);
    }

    [Theory]
    [InlineData(AnotherDate, "2021-01-16")]
    [InlineData(OnTheDate, OnTheDate)]
    [InlineData(null, "15.01.2021")]
    public async Task LinksNothingUnlessExactlyOneEpisodeAiredThatDay(string? firstAired, string? secondAired)
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun));

        // Act
        await MatchAsync(program, Aired(101, 1, firstAired), Aired(201, 2, secondAired));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
        NetworkRequested(0);
    }

    [Fact]
    public async Task CountsEpisodesOutsideTheDeclaredSeasonAsAiredThatDay()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun));
        program.SetManualSeasons([2], [1, 2]).IsSuccess.ShouldBeTrue();

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate), Aired(201, 2, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public async Task CountsAlreadyLinkedEpisodesAsAiredThatDay()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun), ("Annar", FirstRun.AddDays(7)));
        program.Episodes[1].Match(101, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate), Aired(102, 1, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public async Task IgnoresSpecials()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun), ("Annar", FirstRun.AddDays(7)));

        // Act
        await MatchAsync(program, Aired(1, 0, OnTheDate), Aired(101, 1, OnTheDate), Aired(2, 0, "2021-01-22"));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(101);
        program.Episodes[1].TvdbEpisodes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("unmatched")]
    [InlineData("matched")]
    [InlineData("left unmatched")]
    public async Task LinksNothingWhenAnotherEpisodeOfTheProgramHasTheSameFirstRunDate(string other)
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun), ("Annar", FirstRun.AddHours(-3)));
        if (other != "unmatched")
        {
            program.Episodes[1].Match(102, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        }

        if (other == "left unmatched")
        {
            program.Episodes[1].LeaveUnmatched();
        }

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate), Aired(102, 1, AnotherDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
        NetworkRequested(0);
    }

    [Fact]
    public async Task LinksNothingWhenTheEpisodeIsAlreadyLinkedInTheProgram()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun), ("Annar", FirstRun.AddDays(7)));
        program.Episodes[1].Match(101, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Manual);

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
        NetworkRequested(0);
    }

    [Fact]
    public async Task ChoosesAmongTheEpisodesTheTitleFits()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Gestur", FirstRun));

        // Act
        await MatchAsync(program, Titled(101, 1, "Gestur", AnotherDate), Titled(201, 2, "Gestur", OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(201);
    }

    [Fact]
    public async Task LinksNothingWhenTheTitleFitsOnlyAnotherEpisode()
    {
        // Arrange: the fitting episode is linked, so translation matching no longer considers it
        RuvProgram program = Program("Show", ("Gestur", FirstRun), ("Annar", FirstRun.AddDays(7)));
        program.Episodes[1].Match(101, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);

        // Act
        await MatchAsync(program, Titled(101, 1, "Gestur", AnotherDate), Titled(201, 2, "Annar gestur", OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
        NetworkRequested(0);
    }

    [Fact]
    public async Task PreferredSeason_LinksNoTitleCandidateOutsideItWhenOneIsInside()
    {
        // Arrange
        RuvProgram program = Program("Show II", ("Gestur", FirstRun));

        // Act
        await MatchAsync(program, Titled(201, 2, "Gestur", AnotherDate), Titled(301, 3, "Gestur", OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public async Task PreferredSeason_LinksOutsideItWhenNoTitleFits()
    {
        // Arrange
        RuvProgram program = Program("Show II", ("Titill", FirstRun));

        // Act
        await MatchAsync(program, Aired(201, 2, AnotherDate), Aired(301, 3, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(301);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task StrictSeason_LinksOnlyEpisodesInTheDeclaredSeasons(int declaredSeason, bool linked)
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun));
        program.SetManualSeasons([declaredSeason], [1, 2]).IsSuccess.ShouldBeTrue();

        // Act
        await MatchAsync(program, Aired(101, 1, AnotherDate), Titled(201, 2, "Annar titill", OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.Count.ShouldBe(linked ? 1 : 0);
        _ = _tvdb.Received(linked ? 1 : 0).GetEpisodeTranslationAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        NetworkRequested(linked ? 1 : 0);
    }

    [Fact]
    public async Task StrictSeason_LinksNothingWhenTheTitleFitsOnlyEpisodesOutsideIt()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Gestur", FirstRun));
        program.SetManualSeasons([2], [1, 2]).IsSuccess.ShouldBeTrue();

        // Act
        await MatchAsync(program, Titled(101, 1, "Gestur", AnotherDate), Aired(201, 2, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("other")]
    [InlineData(null)]
    public async Task LinksNothingOnAnotherNetworkOrNone(string? slug)
    {
        // Arrange
        NetworkIs(slug);
        RuvProgram program = Program("Show", ("Titill", FirstRun));

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
        NetworkRequested(1);
        _logger.Entries.ShouldNotContain(x => x.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task LinksNothingAndWarnsWhenTheNetworkRequestFails()
    {
        // Arrange
        _tvdb.GetSeriesNetworksAsync(SeriesId, Arg.Any<CancellationToken>())
            .Returns(new Result<SeriesNetworks>(ApiClientErrors.RequestFailed));
        RuvProgram program = Program("Show", ("Titill", FirstRun));

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
        _logger.Entries.ShouldContain(x => x.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task SkipsAnEpisodeWhoseMatchWasRemoved()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun));
        program.Episodes[0].Match(999, 9, 9, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        program.Episodes[0].LeaveUnmatched();

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsAnExistingLinkThatDisagreesWithTheDate()
    {
        // Arrange
        RuvProgram program = Program("Show", ("Titill", FirstRun));
        program.Episodes[0].Match(102, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Automatic);

        // Act
        await MatchAsync(program, Aired(101, 1, OnTheDate), Aired(102, 1, AnotherDate));

        // Assert
        program.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(102);
    }
}
