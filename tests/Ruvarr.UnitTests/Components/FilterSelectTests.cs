using Bunit;

using Ruvarr.Components;
using Ruvarr.Programs.Filters;

using Shouldly;

namespace Ruvarr.UnitTests.Components;

public sealed class FilterSelectTests : BunitContext
{
    private static readonly IReadOnlyList<(MonitoredFilter, string)> Options =
        [(MonitoredFilter.All, "All"), (MonitoredFilter.Monitored, "Yes"), (MonitoredFilter.NotMonitored, "No")];

    private IRenderedComponent<FilterSelect<MonitoredFilter>> RenderChip(MonitoredFilter value, Action<MonitoredFilter>? changed = null) =>
        Render<FilterSelect<MonitoredFilter>>(p => p
            .Add(c => c.Label, "Monitored")
            .Add(c => c.Value, value)
            .Add(c => c.Options, Options)
            .Add(c => c.ValueChanged, v => changed?.Invoke(v)));

    [Fact]
    public void RendersOneOptionPerValueWithItsText()
    {
        IRenderedComponent<FilterSelect<MonitoredFilter>> cut = RenderChip(MonitoredFilter.All);

        cut.FindAll("select option").Select(o => o.TextContent).ShouldBe(["All", "Yes", "No"]);
    }

    [Fact]
    public void NamesTheSelectAfterTheLabel_AndHidesTheVisibleText()
    {
        IRenderedComponent<FilterSelect<MonitoredFilter>> cut = RenderChip(MonitoredFilter.Monitored);

        cut.Find("select").GetAttribute("aria-label").ShouldBe("Monitored filter");
        cut.Find("span").GetAttribute("aria-hidden").ShouldBe("true");
        cut.Find("span").TextContent.ShouldBe("Monitored Yes");
    }

    [Fact]
    public void IsNotActive_WhenTheValueIsTheFirstOption()
    {
        IRenderedComponent<FilterSelect<MonitoredFilter>> cut = RenderChip(MonitoredFilter.All);

        cut.Find("label").ClassList.ShouldNotContain("filter-chip--active");
    }

    [Fact]
    public void IsActive_WhenTheValueIsNotTheFirstOption()
    {
        IRenderedComponent<FilterSelect<MonitoredFilter>> cut = RenderChip(MonitoredFilter.NotMonitored);

        cut.Find("label").ClassList.ShouldContain("filter-chip--active");
    }

    [Fact]
    public void ReportsTheChosenValue()
    {
        MonitoredFilter? chosen = null;
        IRenderedComponent<FilterSelect<MonitoredFilter>> cut = RenderChip(MonitoredFilter.All, v => chosen = v);

        cut.Find("select").Change(MonitoredFilter.NotMonitored.ToString());

        chosen.ShouldBe(MonitoredFilter.NotMonitored);
    }
}
