using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Programs.Domain;

using Shouldly;

using static Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests.RenumberedSeries;

namespace Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests;

// Each step queues what the rule returns, then imports and confirms it at its current Sonarr slot.
public sealed class Sequences
{
    private readonly RenumberedSeries _series = new();
    private readonly Dictionary<RuvEpisode, (int TvdbId, int Number)> _current = [];

    private RuvEpisode Episode(int tvdbId, int newNumber, DateTime? firstRun = null)
    {
        RuvEpisode episode = _series.Episode(tvdbId, firstRun);
        _current[episode] = (tvdbId, newNumber);
        return episode;
    }

    private IReadOnlyList<RuvEpisode> Step()
    {
        IReadOnlyList<Redownload> next = _series.Next();
        foreach (Redownload redownload in next)
        {
            foreach (DownloadQueueItem item in redownload.MoverOf)
            {
                item.MarkMoverRedownloadQueued();
            }

            foreach (DownloadQueueItem item in redownload.TakerOf)
            {
                item.MarkTakerRedownloadQueued();
            }

            (int tvdbId, int number) = _current[redownload.Episode];
            _series.Imported(redownload.Episode, tvdbId, number);
            _series.InSonarr(tvdbId, number, Ruv);
        }

        return [.. next.Select(x => x.Episode)];
    }

    [Fact]
    public void WhenEveryEpisodeShiftsByOne_QueuesFromTheLastBackToTheNewFirst()
    {
        // Arrange: 1→2, 2→3, 3→4 and a new episode 1.
        RuvEpisode one = Episode(101, 2);
        RuvEpisode two = Episode(102, 3);
        RuvEpisode three = Episode(103, 4);
        RuvEpisode newOne = Episode(104, 1);
        _series.Imported(one, 101, 1);
        _series.Imported(two, 102, 2);
        _series.Imported(three, 103, 3);
        _series.InSonarr(104, 1, Ruv);
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 3, Ruv);
        _series.InSonarr(103, 4);

        // Act
        List<IReadOnlyList<RuvEpisode>> steps = [Step(), Step(), Step(), Step(), Step()];

        // Assert
        steps.ShouldSatisfyAllConditions(
            () => steps[0].ShouldBe([three]),
            () => steps[1].ShouldBe([two]),
            () => steps[2].ShouldBe([one]),
            () => steps[3].ShouldBe([newOne]),
            () => steps[4].ShouldBeEmpty());
    }

    [Fact]
    public void WhenTwoEpisodesSwapNumbers_QueuesTheEarliestFirstRunFirst()
    {
        // Arrange
        DateTime earlier = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        RuvEpisode later = Episode(101, 2, earlier.AddDays(7));
        RuvEpisode first = Episode(102, 1, earlier);
        _series.Imported(later, 101, 1);
        _series.Imported(first, 102, 2);
        _series.InSonarr(102, 1, Ruv);
        _series.InSonarr(101, 2, Ruv);

        // Act
        List<IReadOnlyList<RuvEpisode>> steps = [Step(), Step(), Step()];

        // Assert
        steps.ShouldSatisfyAllConditions(
            () => steps[0].ShouldBe([first]),
            () => steps[1].ShouldBe([later]),
            () => steps[2].ShouldBeEmpty());
    }

    [Fact]
    public void WhenThreeEpisodesRotate_BreaksTheCycleOnceAtTheEarliestFirstRun_ThenFollowsTheConfirmedImports()
    {
        // Arrange: 1→2, 2→3, 3→1.
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        RuvEpisode one = Episode(101, 2, start.AddDays(2));
        RuvEpisode two = Episode(102, 3, start);
        RuvEpisode three = Episode(103, 1, start.AddDays(1));
        _series.Imported(one, 101, 1);
        _series.Imported(two, 102, 2);
        _series.Imported(three, 103, 3);
        _series.InSonarr(103, 1, Ruv);
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 3, Ruv);

        // Act
        List<IReadOnlyList<RuvEpisode>> steps = [Step(), Step(), Step(), Step()];

        // Assert
        steps.ShouldSatisfyAllConditions(
            () => steps[0].ShouldBe([two]),
            () => steps[1].ShouldBe([one]),
            () => steps[2].ShouldBe([three]),
            () => steps[3].ShouldBeEmpty());
    }

    [Fact]
    public void WhenABlockOfNewEpisodesIsInserted_QueuesTheMoversThenTheTakers()
    {
        // Arrange: old 1-2 become 3-4, new 1-2.
        RuvEpisode one = Episode(101, 3);
        RuvEpisode two = Episode(102, 4);
        RuvEpisode newOne = Episode(103, 1);
        RuvEpisode newTwo = Episode(104, 2);
        _series.Imported(one, 101, 1);
        _series.Imported(two, 102, 2);
        _series.InSonarr(103, 1, Ruv);
        _series.InSonarr(104, 2, Ruv);
        _series.InSonarr(101, 3);
        _series.InSonarr(102, 4);

        // Act
        List<IReadOnlyList<RuvEpisode>> steps = [Step(), Step(), Step()];

        // Assert
        steps.ShouldSatisfyAllConditions(
            () => steps[0].ShouldBe([one, two], ignoreOrder: true),
            () => steps[1].ShouldBe([newOne, newTwo], ignoreOrder: true),
            () => steps[2].ShouldBeEmpty());
    }
}
