using Ruvarr.Components.Lists;

using Shouldly;

namespace Ruvarr.UnitTests.Components;

public sealed class ListSortTests
{
    private enum Col { A, B }

    private sealed record Row(string Name, int? Value);

    private static readonly Row[] Normal = [new("a", 2), new("b", null), new("c", 1), new("d", 2), new("e", null)];

    private static ListSortKey<Row> Key(Col _) =>
        ListSortKey.By((Row r) => r.Value ?? 0, hasValue: r => r.Value is not null);

    private static string Names(ListSort<Col> sort) => string.Concat(sort.Apply(Normal, Key).Select(r => r.Name));

    [Fact]
    public void ThreeClicks_SortAscending_ThenDescending_ThenBackToTheNormalOrder()
    {
        ListSort<Col> sort = new();

        sort.Cycle(Col.A);
        string ascending = Names(sort);
        sort.Cycle(Col.A);
        string descending = Names(sort);
        sort.Cycle(Col.A);
        string off = Names(sort);

        ascending.ShouldBe("cadbe");
        descending.ShouldBe("adcbe");
        off.ShouldBe("abcde");
        sort.IsSorted.ShouldBeFalse();
    }

    [Fact]
    public void ClickingAnotherColumn_StartsAgainAtAscending()
    {
        ListSort<Col> sort = new();
        sort.Cycle(Col.A);
        sort.Cycle(Col.A);

        sort.Cycle(Col.B);

        sort.Column.ShouldBe(Col.B);
        sort.Descending.ShouldBeFalse();
    }

    [Fact]
    public void NextAction_NamesWhatTheNextClickDoes()
    {
        ListSort<Col> sort = new();
        string first = sort.NextAction(Col.A);
        sort.Cycle(Col.A);
        string second = sort.NextAction(Col.A);
        string other = sort.NextAction(Col.B);
        sort.Cycle(Col.A);
        string third = sort.NextAction(Col.A);

        new[] { first, second, other, third }.ShouldBe(["Sort ascending", "Sort descending", "Sort ascending", "Clear sorting"]);
    }

    [Fact]
    public void Reverse_DoesNothing_WhenNoColumnIsSorted()
    {
        ListSort<Col> sort = new();

        sort.Reverse();

        sort.Descending.ShouldBeFalse();
    }
}
