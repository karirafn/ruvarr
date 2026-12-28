using Ruvarr.Contracts;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Components;

public sealed class EpisodeStripLayoutTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    private static EpisodeSummary Episode(int day, int? number = null, LibraryStatus? status = null, string? id = null) => new(
        EpisodeTitle: number is { } n ? $"Þáttur {n} af 30" : "RIFF",
        EpisodeRuvId: id ?? $"ep{day}",
        EpisodeDescription: "",
        TvdbMatches: [],
        FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day),
        RuvUrl: null,
        Duration: TimeSpan.FromMinutes(7),
        SonarrStatus: null,
        LibraryStatus: status is { } s ? new LibraryStatusView(s) : null,
        RuvEpisodeNumber: number);

    private static EpisodeStripLayout Layout(int? stated, params EpisodeSummary[] episodes) =>
        EpisodeStripLayout.For(episodes, stated, downloadProgress: null, Now);

    private static string[] Ids(EpisodeStripLayout layout) =>
        [.. layout.Segments.Select(s => s.EpisodeRuvId ?? "-")];

    [Fact]
    public void StatesTheSeasonLength_WhenRuvStatesMoreEpisodesThanAreAvailable()
    {
        // Act
        EpisodeStripLayout sut = Layout(3, Episode(1, 1), Episode(2, 2));

        // Assert
        sut.AvailableCount.ShouldBe(2);
        sut.StatedSeasonLength.ShouldBe(3);
        sut.Label.ShouldBe("2 of 3 episodes on RÚV");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    [InlineData(1)]
    public void StatesNoSeasonLength_WhenRuvStatesNoMoreThanAreAvailable(int? stated)
    {
        // Act
        EpisodeStripLayout sut = Layout(stated, Episode(1, 1), Episode(2, 2));

        // Assert
        sut.StatedSeasonLength.ShouldBeNull();
        sut.Label.ShouldBe("2 episodes on RÚV");
    }

    [Fact]
    public void LabelsOneEpisodeInTheSingular()
    {
        // Act
        EpisodeStripLayout sut = Layout(null, Episode(1));

        // Assert
        sut.Label.ShouldBe("1 episode on RÚV");
    }

    [Fact]
    public void HasNoStrip_ForOneEpisodeAndNoLargerStatedLength()
    {
        // Act
        EpisodeStripLayout sut = Layout(1, Episode(1, 1));

        // Assert
        sut.HasStrip.ShouldBeFalse();
    }

    [Fact]
    public void HasAStrip_ForOneEpisodeOfALargerStatedLength()
    {
        // Act
        EpisodeStripLayout sut = Layout(3, Episode(1, 2));

        // Assert
        sut.HasStrip.ShouldBeTrue();
        Ids(sut).ShouldBe(["-", "ep1", "-"]);
    }

    [Fact]
    public void HasOneSlotPerStatedEpisode_WithTheMissingOnesNotOnRuv()
    {
        // Arrange
        EpisodeSummary[] episodes = [.. Enumerable.Range(1, 24).Select(n => Episode(n, n))];

        // Act
        EpisodeStripLayout sut = Layout(30, episodes);

        // Assert
        sut.Segments.Count.ShouldBe(30);
        sut.Segments.Count(s => s.Kind == EpisodeStripKind.NotOnRuv).ShouldBe(6);
        sut.Segments.Skip(24).ShouldAllBe(s => s.Kind == EpisodeStripKind.NotOnRuv);
    }

    [Theory]
    [InlineData(LibraryStatus.InLibrary, nameof(EpisodeStripKind.InLibrary))]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, nameof(EpisodeStripKind.InLibrary))]
    [InlineData(LibraryStatus.Downloading, nameof(EpisodeStripKind.Downloading))]
    [InlineData(LibraryStatus.Missing, nameof(EpisodeStripKind.Missing))]
    [InlineData(LibraryStatus.Failed, nameof(EpisodeStripKind.Failed))]
    [InlineData(LibraryStatus.Exhausted, nameof(EpisodeStripKind.Failed))]
    [InlineData(LibraryStatus.Pending, nameof(EpisodeStripKind.NotInLibrary))]
    [InlineData(LibraryStatus.Importing, nameof(EpisodeStripKind.NotInLibrary))]
    [InlineData(LibraryStatus.NotTracked, nameof(EpisodeStripKind.NotInLibrary))]
    public void ColoursASegmentByItsLibraryStatus(LibraryStatus status, string expected)
    {
        // Act
        EpisodeStripLayout sut = Layout(null, Episode(1, status: status));

        // Assert
        sut.Segments.Single().Kind.ToString().ShouldBe(expected);
    }

    [Fact]
    public void ShowsASegmentWithoutStatusAsNotInLibrary()
    {
        // Act
        EpisodeStripLayout sut = Layout(null, Episode(1));

        // Assert
        sut.Segments.Single().Kind.ShouldBe(EpisodeStripKind.NotInLibrary);
        sut.Segments.Single().Tooltip.ShouldBe("Not in library");
    }

    [Fact]
    public void FillsADownloadingSegmentToTheDownloadPercent()
    {
        // Act
        EpisodeStripLayout sut = EpisodeStripLayout.For([Episode(1, status: LibraryStatus.Downloading), Episode(2, status: LibraryStatus.InLibrary)], null, new PercentDownloaded(62), Now);

        // Assert
        sut.Segments[0].Percent.ShouldBe(62);
        sut.Segments[0].Tooltip.ShouldBe("Downloading 62%");
        sut.Segments[1].Percent.ShouldBeNull();
    }

    [Fact]
    public void FillsAFinishingSegment_AndReadsFinishingUp()
    {
        // Act
        EpisodeStripLayout sut = EpisodeStripLayout.For([Episode(1, status: LibraryStatus.Downloading)], null, new FinishingUp(), Now);

        // Assert
        sut.Segments[0].Percent.ShouldBe(100);
        sut.Segments[0].Tooltip.ShouldBe("Finishing up");
    }

    [Fact]
    public void OrdersSegmentsByRuvEpisodeNumber()
    {
        // Act
        EpisodeStripLayout sut = Layout(3, Episode(1, 3), Episode(2, 1), Episode(3, 2));

        // Assert
        Ids(sut).ShouldBe(["ep2", "ep3", "ep1"]);
    }

    [Fact]
    public void FillsTheFreePlacesWithUnnumberedEpisodesInAirDateOrder()
    {
        // Act
        EpisodeStripLayout sut = Layout(5, Episode(5), Episode(1, 2), Episode(3), Episode(2, 4));

        // Assert
        Ids(sut).ShouldBe(["ep3", "ep1", "ep5", "ep2", "-"]);
    }

    [Fact]
    public void OrdersByAirDateWithoutOutlines_WhenNoEpisodeHasANumber()
    {
        // Act
        EpisodeStripLayout sut = Layout(5, Episode(2), Episode(1));

        // Assert
        Ids(sut).ShouldBe(["ep1", "ep2"]);
    }

    [Fact]
    public void OrdersByAirDateWithoutOutlines_WhenRuvStatesFewerEpisodesThanAreAvailable()
    {
        // Act
        EpisodeStripLayout sut = Layout(2, Episode(1, 2), Episode(2, 1), Episode(3, 3));

        // Assert
        Ids(sut).ShouldBe(["ep1", "ep2", "ep3"]);
    }

    [Fact]
    public void OrdersByAirDate_WhenRuvStatesNoLength()
    {
        // Act
        EpisodeStripLayout sut = Layout(null, Episode(1, 2), Episode(2, 1));

        // Assert
        Ids(sut).ShouldBe(["ep1", "ep2"]);
    }

    [Fact]
    public void TreatsARepeatedNumberAsNoNumber()
    {
        // Act
        EpisodeStripLayout sut = Layout(4, Episode(1, 3), Episode(2, 3), Episode(3, 1));

        // Assert
        Ids(sut).ShouldBe(["ep3", "ep1", "ep2", "-"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void TreatsANumberOutsideTheSeasonAsNoNumber(int number)
    {
        // Act
        EpisodeStripLayout sut = Layout(4, Episode(1, number), Episode(2, 1));

        // Assert
        Ids(sut).ShouldBe(["ep2", "ep1", "-", "-"]);
    }

    [Fact]
    public void NamesTheEpisodeNumberInTheTooltip_WhenItPlacedTheSegment()
    {
        // Act
        EpisodeStripLayout sut = Layout(3, Episode(1, 2, LibraryStatus.InLibrary), Episode(2));

        // Assert
        sut.Segments.Select(s => s.Tooltip).ShouldBe(["Not in library", "Episode 2 · In library", "Not on RÚV"]);
    }

    [Fact]
    public void NamesNoEpisodeNumber_WhenTheOrderIsByAirDate()
    {
        // Act
        EpisodeStripLayout sut = Layout(null, Episode(1, 2, LibraryStatus.Missing), Episode(2, 1));

        // Assert
        sut.Segments[0].Tooltip.ShouldBe("Missing");
    }

    [Fact]
    public void NamesTheNumberOfAnOutlinedSegment_WhenEveryTitleIsNumbered()
    {
        // Act
        EpisodeStripLayout sut = Layout(3, Episode(1, 1), Episode(2, 3));

        // Assert
        sut.Segments[1].Tooltip.ShouldBe("Episode 2 · Not on RÚV");
    }

    [Fact]
    public void MergesNeighboursOfTheSameStatus_AboveOneHundredSegments()
    {
        // Arrange
        EpisodeSummary[] episodes = [.. Enumerable.Range(1, 101).Select(n => Episode(n, n, n <= 50 ? LibraryStatus.InLibrary : null))];

        // Act
        EpisodeStripLayout sut = Layout(110, episodes);

        // Assert
        sut.Blocks.Select(b => (b.Kind, b.Count)).ShouldBe([
            (EpisodeStripKind.InLibrary, 50), (EpisodeStripKind.NotInLibrary, 51), (EpisodeStripKind.NotOnRuv, 9)]);
        sut.Blocks[0].Tooltip.ShouldBe("50 × in library");
    }

    [Fact]
    public void KeepsOneBlockPerSegment_AtOneHundredSegments()
    {
        // Arrange
        EpisodeSummary[] episodes = [.. Enumerable.Range(1, 100).Select(n => Episode(n, n, LibraryStatus.InLibrary))];

        // Act
        EpisodeStripLayout sut = Layout(100, episodes);

        // Assert
        sut.Blocks.Count.ShouldBe(100);
        sut.Blocks.ShouldAllBe(b => b.Count == 1);
        sut.Blocks[0].Tooltip.ShouldBe("Episode 1 · In library");
    }

    [Fact]
    public void TotalsEachStatusPresentInLegendOrder()
    {
        // Act
        EpisodeStripLayout sut = Layout(8,
            Episode(1, 1, LibraryStatus.NotTracked),
            Episode(2, 2, LibraryStatus.Failed),
            Episode(3, 3, LibraryStatus.InLibrary),
            Episode(4, 4, LibraryStatus.InLibraryViaRuvarr),
            Episode(5, 5, LibraryStatus.Missing),
            Episode(6, 6, LibraryStatus.Downloading));

        // Assert
        sut.Totals.Select(t => t.Text).ShouldBe(
            ["2 in library", "1 downloading", "1 missing", "1 failed", "1 not in library", "2 not on RÚV"]);
    }

    [Fact]
    public void TotalsOnlyTheStatusesPresent()
    {
        // Act
        EpisodeStripLayout sut = Layout(null, Episode(1, status: LibraryStatus.InLibrary), Episode(2, status: LibraryStatus.Missing));

        // Assert
        sut.Totals.Select(t => t.Text).ShouldBe(["1 in library", "1 missing"]);
    }
}
