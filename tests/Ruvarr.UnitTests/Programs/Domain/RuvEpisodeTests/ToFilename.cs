using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class ToFilename
{
    private static readonly StreamFormat FullHdAvc = StreamFormat.FromVariant((1920, 1080), "avc1.640028,mp4a.40.2");

    [Fact]
    public void ReturnsFilename_WithProgramName_and_EpisodeTitle_WhenSeriesIsNotMatched_and_EpisodeIsNotMatched()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder()
            .WithName("Awesome Show")
            .Build();
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithTitle("Terrible Title")
            .Build();

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe("Awesome.Show.Terrible.Title.1080p.WEB-DL.H.264-RUV.mp4");
    }

    [Theory]
    [InlineData("Awesome Show", "Terrible Title", "Awesome.Show.Terrible.Title.1080p.WEB-DL.H.264-RUV.mp4")]
    [InlineData("Gettu betur í 40 ár", "Þáttur 1 af 2", "Gettu.betur.í.40.ár.Þáttur.1.af.2.1080p.WEB-DL.H.264-RUV.mp4")]
    public void ReturnsFilename_WithSeriesName_and_EpisodeTitle_WhenSeriesIsMatched_and_EpisodeIsNotMatched(string seriesName, string episodeName, string expected)
    {
        // Arrange
        TvdbSeries series = new TvdbSeriesBuilder()
            .WithName(seriesName)
            .Build();
        RuvProgram program = new RuvProgramBuilder().Build();
        program.MatchTvdb(series);
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithTitle(episodeName)
            .Build();

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe(expected);
    }

    [Fact]
    public void ReturnsFilename_WithSeriesName_and_SeriesAndEpisodeNumber_WhenSeriesIsMatched_and_EpisodeIsMatched()
    {
        // Arrange
        TvdbSeries series = new TvdbSeriesBuilder()
            .WithName("Awesome Show")
            .Build();
        RuvProgram program = new RuvProgramBuilder().Build();
        program.MatchTvdb(series);
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .Build();
        sut.Match(1234, 2, 3, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe("Awesome.Show.S02E03.1080p.WEB-DL.H.264-RUV.mp4");
    }

    [Fact]
    public void ReturnsMultiEpisodeFilename_WhenMatchedToMultipleEpisodes()
    {
        // Arrange
        TvdbSeries series = new TvdbSeriesBuilder()
            .WithName("Awesome Show")
            .Build();
        RuvProgram program = new RuvProgramBuilder().Build();
        program.MatchTvdb(series);
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .Build();
        sut.MatchMultiple(
        [
            TvdbEpisode.Create(100, 1, 1),
            TvdbEpisode.Create(101, 1, 2),
        ], SonarrStatuses.NotTracked, MatchOrigin.Manual);

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe("Awesome.Show.S01E01E02.1080p.WEB-DL.H.264-RUV.mp4");
    }

    [Fact]
    public void WhenEpisodeTitleIsNfd_AndEpisodeIsUnmatched_ToFilenameYieldsNfcTitle()
    {
        // Arrange
        // NFD title uses \uXXXX C# escape sequences — the source file stores
        // literal backslash-u so git/editor normalization cannot collapse the
        // combining diacritics to NFC at save time.
        // ö (NFD) = o + U+0308 (combining diaeresis); á (NFD) = a + U+0301 (combining acute)
        RuvProgram program = new RuvProgramBuilder()
            .WithName("Blja")
            .Build();
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithTitle("Skjaldbo\u0308kustra\u0301kur")
            .Build();

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe("Blja.Skjaldbökustrákur.1080p.WEB-DL.H.264-RUV.mp4");
    }

    [Theory]
    [InlineData("Home Alone", 1990, "Home.Alone.1990.1080p.WEB-DL.H.264-RUV.mp4")]
    [InlineData("Riða (Director's Cut)", 2024, "Riða.Director.s.Cut.2024.1080p.WEB-DL.H.264-RUV.mp4")]
    public void ReturnsFilename_WithMovieTitle_and_Year_WhenProgramIsMatchedToAMovie(string movieName, int year, string expected)
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder()
            .WithName("Aleinn heima")
            .WithMovieCandidate()
            .Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName(movieName).WithYear(year).Build());
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithTitle("Aleinn heima")
            .Build();

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe(expected);
    }

    [Fact]
    public void ReturnsNameOnce_WhenUnmatchedEpisodeTitleEqualsProgramName()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithName("Aleinn heima").Build();
        RuvEpisode sut = new RuvEpisodeBuilder().WithProgram(program).WithTitle("Aleinn heima").Build();

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe("Aleinn.heima.1080p.WEB-DL.H.264-RUV.mp4");
    }

    private static RuvEpisode TishTashS01E33()
    {
        TvdbSeries series = new TvdbSeriesBuilder()
            .WithName("Tish Tash")
            .Build();
        RuvProgram program = new RuvProgramBuilder().Build();
        program.MatchTvdb(series);
        RuvEpisode episode = new RuvEpisodeBuilder()
            .WithProgram(program)
            .Build();
        episode.Match(1234, 1, 33, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        return episode;
    }

    [Fact]
    public void TagsResolutionSourceAndCodec_ForAMatchedEpisode()
    {
        // Arrange
        RuvEpisode sut = TishTashS01E33();

        // Act
        string result = sut.ToFilename(FullHdAvc);

        // Assert
        result.ShouldBe("Tish.Tash.S01E33.1080p.WEB-DL.H.264-RUV.mp4");
    }

    [Fact]
    public void LeavesOutTheCodec_WhenItIsUnknown()
    {
        // Arrange
        RuvEpisode sut = TishTashS01E33();

        // Act
        string result = sut.ToFilename(StreamFormat.FromVariant((1920, 1080), codecs: null));

        // Assert
        result.ShouldBe("Tish.Tash.S01E33.1080p.WEB-DL-RUV.mp4");
    }

    [Fact]
    public void LeavesOutTheResolution_WhenItIsUnknown()
    {
        // Arrange
        RuvEpisode sut = TishTashS01E33();

        // Act
        string result = sut.ToFilename(StreamFormat.FromVariant(resolution: null, "hvc1.1.6.L120.90"));

        // Assert
        result.ShouldBe("Tish.Tash.S01E33.WEB-DL.H.265-RUV.mp4");
    }

    [Fact]
    public void KeepsOnlyTheSource_WhenTheFormatIsUnknown()
    {
        // Arrange
        RuvEpisode sut = TishTashS01E33();

        // Act
        string result = sut.ToFilename(StreamFormat.Unknown);

        // Assert
        result.ShouldBe("Tish.Tash.S01E33.WEB-DL-RUV.mp4");
    }

    [Fact]
    public void TagsAMovie_AfterItsYear_WhenTheFormatIsUnknown()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder()
            .WithName("Aleinn heima")
            .WithMovieCandidate()
            .Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        RuvEpisode sut = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithTitle("Aleinn heima")
            .Build();

        // Act
        string result = sut.ToFilename(StreamFormat.Unknown);

        // Assert
        result.ShouldBe("Home.Alone.1990.WEB-DL-RUV.mp4");
    }
}
