using Ruvarr.Components.Lists;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Lists;

public sealed class ListScrollAnchorTests
{
    private static readonly int[] Before = [1, 2, 3, 4, 5, 6];

    [Fact]
    public void ShiftsDownOneRow_WhenARowIsAddedAbove()
    {
        int shift = ListScrollAnchor.Shift(["4", "5"], Before, [1, 9, 2, 3, 4, 5, 6]);

        shift.ShouldBe(ListRow.Height);
    }

    [Fact]
    public void ShiftsUpOneRow_WhenARowIsRemovedAbove()
    {
        int shift = ListScrollAnchor.Shift(["4", "5"], Before, [1, 3, 4, 5, 6]);

        shift.ShouldBe(-ListRow.Height);
    }

    [Fact]
    public void FollowsTheAnchor_WhenRowsAreReSortedAbove()
    {
        int shift = ListScrollAnchor.Shift(["4", "5"], Before, [2, 3, 5, 1, 4, 6]);

        shift.ShouldBe(ListRow.Height);
    }

    [Fact]
    public void AnchorsOnTheFirstSurvivingRow_AndShiftsByItsMove()
    {
        int shift = ListScrollAnchor.Shift(["4", "5"], Before, [1, 2, 5, 6]);

        shift.ShouldBe(-2 * ListRow.Height);
    }

    [Fact]
    public void DoesNotShift_WhenNoRowOnScreenSurvives()
    {
        int shift = ListScrollAnchor.Shift(["4", "5"], Before, [1, 2, 3, 6]);

        shift.ShouldBe(0);
    }

    [Fact]
    public void DoesNotShift_WhenChangesAreOnlyBelow()
    {
        int shift = ListScrollAnchor.Shift(["2", "3"], Before, [1, 2, 3, 4, 9, 5]);

        shift.ShouldBe(0);
    }

    [Fact]
    public void DoesNotShift_WhenNoRowsAreOnScreen()
    {
        int shift = ListScrollAnchor.Shift([], Before, [9, 1, 2, 3, 4, 5, 6]);

        shift.ShouldBe(0);
    }

    [Fact]
    public void DoesNotShift_WhenTheRowsOnScreenAreUnknown()
    {
        int shift = ListScrollAnchor.Shift(null, Before, [9, 1, 2, 3, 4, 5, 6]);

        shift.ShouldBe(0);
    }

    [Fact]
    public void SkipsIds_ThatWereNotInTheOldOrder()
    {
        int shift = ListScrollAnchor.Shift(["x", "77", "4"], Before, [9, 1, 2, 3, 4, 5, 6, 77]);

        shift.ShouldBe(ListRow.Height);
    }
}
