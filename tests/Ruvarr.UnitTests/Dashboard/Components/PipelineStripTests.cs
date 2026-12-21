using AngleSharp.Dom;

using Bunit;

using Ruvarr.Dashboard.Components;
using Ruvarr.Dashboard.Queries.GetPipelineHealth;
using Ruvarr.SonarrWebhook;
using Ruvarr.UnitTests.Dashboard.Queries.GetPipelineHealthHandlerTests;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Components;

public sealed class PipelineStripTests : DashboardSectionTestBase
{
    [Fact]
    public void ShowsFourStagesWithUnknownDots_WhileLoading()
    {
        // Arrange
        NeverReturns<GetPipelineHealthQuery, PipelineHealth>();

        // Act
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();

        // Assert
        IReadOnlyList<IElement> stages = cut.FindAll("button.stage");
        stages.Select(s => s.FirstChild!.NextSibling!.TextContent.Trim()).Count().ShouldBe(4);
        stages.ShouldAllBe(s => s.ClassList.Contains("stage--unknown"));
        cut.Find(".strip__skeleton").ShouldNotBeNull();
    }

    [Fact]
    public void ShowsARadarrStageWithItsWebhookAndFolderCheck_OnlyWhenRadarrIsConfigured()
    {
        // Arrange
        Returns<GetPipelineHealthQuery, PipelineHealth>(PipelineHealthStatusTests.Healthy() with { IsRadarrConfigured = true });

        // Act
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();
        cut.WaitForAssertion(() => cut.FindAll("button.stage").Count.ShouldBe(5), Wait);
        cut.FindAll("button.stage")[4].Click();

        // Assert
        cut.FindAll("button.stage")[4].TextContent.Trim().ShouldBe("Radarr, healthy");
        cut.FindAll(".strip__job-name").Select(h => h.FirstChild!.TextContent.Trim()).ShouldBe(["Webhook", "Folder check"]);
    }

    [Fact]
    public void HidesTheRadarrStage_WhenRadarrIsNotConfigured()
    {
        // Arrange
        Returns<GetPipelineHealthQuery, PipelineHealth>(PipelineHealthStatusTests.Healthy());

        // Act
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();

        // Assert
        cut.WaitForAssertion(() => cut.FindAll(".stage--healthy").Count.ShouldBe(4), Wait);
        cut.FindAll("button.stage").Select(s => s.TextContent.Trim()).ShouldNotContain(t => t.StartsWith("Radarr"));
    }

    [Fact]
    public void ColoursEachStageByItsStatus()
    {
        // Arrange
        PipelineHealth health = PipelineHealthStatusTests.Healthy() with
        {
            EpisodeSync = PipelineHealthStatusTests.Healthy().EpisodeSync with { IsRunning = true },
            Download = PipelineHealthStatusTests.Healthy().Download with { ExhaustedCount = 1 },
            SonarrWebhook = PipelineHealthStatusTests.Healthy().SonarrWebhook with { Status = SonarrWebhookStatus.NotConfigured },
        };
        Returns<GetPipelineHealthQuery, PipelineHealth>(health);

        // Act
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();

        // Assert
        cut.WaitForAssertion(() => cut.FindAll(".stage--running").Count.ShouldBe(1), Wait);
        cut.FindAll("button.stage").Select(s => s.TextContent.Trim()).ShouldBe([
            "RÚV, running", "Matching, healthy", "Download, failing", "Sonarr, unknown",
        ]);
    }

    [Fact]
    public void OpensAStageAsADisclosure_ShowingEachJobsLastNextAndPending()
    {
        // Arrange
        Returns<GetPipelineHealthQuery, PipelineHealth>(PipelineHealthStatusTests.Healthy());
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();
        cut.WaitForAssertion(() => cut.FindAll(".stage--healthy").Count.ShouldBe(4), Wait);
        cut.FindAll(".strip__panel").ShouldBeEmpty();

        // Act
        cut.FindAll("button.stage")[0].Click();

        // Assert
        cut.FindAll("button.stage")[0].GetAttribute("aria-expanded").ShouldBe("true");
        cut.FindAll("button.stage")[1].GetAttribute("aria-expanded").ShouldBe("false");
        cut.FindAll(".strip__job-name").Select(n => n.TextContent).ShouldBe(["Program refresh", "Episode sync"]);
        cut.FindAll(".strip__job")[0].QuerySelectorAll("dt").Select(d => d.TextContent).ShouldBe(["Last run", "Next run", "Queued last run"]);
        cut.FindAll(".strip__job")[0].QuerySelectorAll("dd")[2].TextContent.ShouldBe("761");
    }

    [Fact]
    public void ShowsTheCallbackUrlAndFolder_InTheSonarrPanel()
    {
        // Arrange
        Returns<GetPipelineHealthQuery, PipelineHealth>(PipelineHealthStatusTests.Healthy());
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();
        cut.WaitForAssertion(() => cut.FindAll(".stage--healthy").Count.ShouldBe(4), Wait);

        // Act
        cut.FindAll("button.stage")[3].Click();

        // Assert
        cut.FindAll(".strip__url").Select(u => u.TextContent).ShouldBe(["http://172.17.0.5:8080/api/sonarr/webhook", "/data/torrents/tv"]);
    }

    [Fact]
    public void ClosesThePanel_OnEscape_AndOnASecondClick()
    {
        // Arrange
        Returns<GetPipelineHealthQuery, PipelineHealth>(PipelineHealthStatusTests.Healthy());
        IRenderedComponent<PipelineStrip> cut = Render<PipelineStrip>();
        cut.WaitForAssertion(() => cut.FindAll(".stage--healthy").Count.ShouldBe(4), Wait);
        cut.FindAll("button.stage")[1].Click();

        // Act
        cut.Find(".strip").KeyDown("Escape");

        // Assert
        cut.FindAll(".strip__panel").ShouldBeEmpty();
        cut.FindAll("button.stage")[1].GetAttribute("aria-expanded").ShouldBe("false");
        cut.FindAll("button.stage")[1].Click();
        cut.FindAll("button.stage")[1].Click();
        cut.FindAll(".strip__panel").ShouldBeEmpty();
    }
}
