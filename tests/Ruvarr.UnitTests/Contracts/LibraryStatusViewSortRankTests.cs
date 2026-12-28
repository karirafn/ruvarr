using Ruvarr.Contracts;

using Shouldly;

namespace Ruvarr.UnitTests.Contracts;

public sealed class LibraryStatusViewSortRankTests
{
    [Fact]
    public void RanksTheStatusesInTheAscendingOrder_WithFailedAndExhaustedTogether()
    {
        LibraryStatus[] ascending =
        [
            LibraryStatus.Failed, LibraryStatus.Missing, LibraryStatus.Downloading, LibraryStatus.Pending,
            LibraryStatus.Importing, LibraryStatus.NotTracked, LibraryStatus.InLibrary, LibraryStatus.InLibraryViaRuvarr,
        ];

        int[] ranks = [.. ascending.Select(s => new LibraryStatusView(s).SortRank)];

        ranks.ShouldBe([0, 1, 2, 3, 4, 5, 6, 7]);
        new LibraryStatusView(LibraryStatus.Exhausted).SortRank.ShouldBe(0);
    }

    [Fact]
    public void IgnoresThePercentAndTheRetryTime()
    {
        LibraryStatusView a = new(LibraryStatus.Downloading, new PercentDownloaded(10));
        LibraryStatusView b = new(LibraryStatus.Downloading, new FinishingUp(), DateTime.UtcNow);

        a.SortRank.ShouldBe(b.SortRank);
    }
}
