using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Commands.AddProgramToRadarr;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.GetRadarrQualityProfiles;
using Ruvarr.Programs.Queries.GetRadarrRootFolders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.AddToRadarrDialogTests;

public sealed class LoadStates : BunitContext
{
    private const string UnreachableMessage =
        "Could not connect to Radarr. Check the Radarr URL and API key in Settings, then retry.";
    private const string NoRootFoldersMessage =
        "Radarr has no root folders. Add one in Radarr under Settings → Media Management, then reload.";
    private const string NoQualityProfilesMessage =
        "Radarr has no quality profiles. Add one in Radarr under Settings → Profiles, then reload.";

    private static readonly Result<IReadOnlyList<RadarrRootFolder>> RootFoldersFailure = new(ApiClientErrors.RequestFailed);
    private static readonly Result<IReadOnlyList<RadarrQualityProfile>> QualityProfilesFailure = new(ApiClientErrors.RequestFailed);
    private static readonly Result<IReadOnlyList<RadarrRootFolder>> SomeRootFolders = new([new RadarrRootFolder(1, "/data/media/movies")]);
    private static readonly Result<IReadOnlyList<RadarrQualityProfile>> SomeQualityProfiles = new([new RadarrQualityProfile(7, "HD-1080p")]);
    private static readonly Result<IReadOnlyList<RadarrRootFolder>> NoRootFolders = new(Array.Empty<RadarrRootFolder>());
    private static readonly Result<IReadOnlyList<RadarrQualityProfile>> NoQualityProfiles = new(Array.Empty<RadarrQualityProfile>());

    private readonly IRequestHandler<GetRadarrRootFoldersQuery, Result<IReadOnlyList<RadarrRootFolder>>> _rootFolders =
        Substitute.For<IRequestHandler<GetRadarrRootFoldersQuery, Result<IReadOnlyList<RadarrRootFolder>>>>();
    private readonly IRequestHandler<GetRadarrQualityProfilesQuery, Result<IReadOnlyList<RadarrQualityProfile>>> _qualityProfiles =
        Substitute.For<IRequestHandler<GetRadarrQualityProfilesQuery, Result<IReadOnlyList<RadarrQualityProfile>>>>();
    private readonly IRequestHandler<AddProgramToRadarrCommand> _addHandler =
        Substitute.For<IRequestHandler<AddProgramToRadarrCommand>>();

    public LoadStates()
    {
        Services.AddTransient(_ => _rootFolders);
        Services.AddTransient(_ => _qualityProfiles);
        Services.AddTransient(_ => _addHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<IRenderedComponent<AddToRadarrDialog>> OpenAsync(
        Result<IReadOnlyList<RadarrRootFolder>> rootFolders,
        Result<IReadOnlyList<RadarrQualityProfile>> qualityProfiles)
    {
        _rootFolders.Handle(Arg.Any<GetRadarrRootFoldersQuery>(), Arg.Any<CancellationToken>()).Returns(rootFolders);
        _qualityProfiles.Handle(Arg.Any<GetRadarrQualityProfilesQuery>(), Arg.Any<CancellationToken>()).Returns(qualityProfiles);
        IRenderedComponent<AddToRadarrDialog> cut = Render<AddToRadarrDialog>();
        await cut.InvokeAsync(() => cut.Instance.OpenAsync(ruvId: 1, title: "The Family Stone", year: 2005));
        return cut;
    }

    private static IElement RootFolderSelect(IRenderedComponent<AddToRadarrDialog> cut) => cut.FindAll("select")[0];

    private static IElement QualityProfileSelect(IRenderedComponent<AddToRadarrDialog> cut) => cut.FindAll("select")[1];

    private static IElement AddButton(IRenderedComponent<AddToRadarrDialog> cut) => cut.Find(".dialog-button--primary");

    private static string[] Alerts(IRenderedComponent<AddToRadarrDialog> cut) =>
        [.. cut.FindAll("[role=alert]").Select(e => e.TextContent.Trim())];

    private static string[] ButtonLabels(IRenderedComponent<AddToRadarrDialog> cut) =>
        [.. cut.FindAll("button").Select(e => e.TextContent.Trim())];

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task WhenEitherQueryFails_ShowsUnreachableMessageWithRetry(bool rootFoldersFail, bool qualityProfilesFail)
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(
            rootFoldersFail ? RootFoldersFailure : SomeRootFolders,
            qualityProfilesFail ? QualityProfilesFailure : SomeQualityProfiles);

        // Assert
        Alerts(cut).ShouldBe([UnreachableMessage]);
        ButtonLabels(cut).ShouldContain("Retry");
        cut.Find("[role=alert] a").GetAttribute("href").ShouldBe("/settings");
        RootFolderSelect(cut).HasAttribute("disabled").ShouldBeTrue();
        QualityProfileSelect(cut).HasAttribute("disabled").ShouldBeTrue();
        RootFolderSelect(cut).GetAttribute("aria-describedby").ShouldBe("radarr-load-error");
        QualityProfileSelect(cut).GetAttribute("aria-describedby").ShouldBe("radarr-load-error");
        AddButton(cut).HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task WhenOneQueryFailsAndTheOtherIsEmpty_UnreachableTakesPriority()
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(RootFoldersFailure, NoQualityProfiles);

        // Assert
        Alerts(cut).ShouldBe([UnreachableMessage]);
        ButtonLabels(cut).ShouldNotContain("Reload");
    }

    [Fact]
    public async Task WhenNoRootFolders_ShowsRootFolderMessageWithReload()
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(NoRootFolders, SomeQualityProfiles);

        // Assert
        cut.Find("#radarr-root-folder-error").TextContent.Trim().ShouldBe(NoRootFoldersMessage);
        Alerts(cut).ShouldBe([NoRootFoldersMessage]);
        ButtonLabels(cut).Count(l => l == "Reload").ShouldBe(1);
        IElement select = RootFolderSelect(cut);
        select.HasAttribute("disabled").ShouldBeTrue();
        select.GetAttribute("aria-describedby").ShouldBe("radarr-root-folder-error");
        select.QuerySelectorAll("option").Select(o => o.TextContent).ShouldBe(["No root folders in Radarr"]);
        QualityProfileSelect(cut).HasAttribute("disabled").ShouldBeFalse();
        AddButton(cut).HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task WhenNoQualityProfiles_ShowsQualityProfileMessageWithReload()
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, NoQualityProfiles);

        // Assert
        cut.Find("#radarr-quality-profile-error").TextContent.Trim().ShouldBe(NoQualityProfilesMessage);
        Alerts(cut).ShouldBe([NoQualityProfilesMessage]);
        ButtonLabels(cut).Count(l => l == "Reload").ShouldBe(1);
        IElement select = QualityProfileSelect(cut);
        select.HasAttribute("disabled").ShouldBeTrue();
        select.GetAttribute("aria-describedby").ShouldBe("radarr-quality-profile-error");
        select.QuerySelectorAll("option").Select(o => o.TextContent).ShouldBe(["No quality profiles in Radarr"]);
        RootFolderSelect(cut).HasAttribute("disabled").ShouldBeFalse();
        AddButton(cut).HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task WhenNoRootFoldersAndNoQualityProfiles_ShowsBothMessagesWithOneReload()
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(NoRootFolders, NoQualityProfiles);

        // Assert
        Alerts(cut).ShouldBe([NoRootFoldersMessage, NoQualityProfilesMessage]);
        ButtonLabels(cut).Count(l => l == "Reload").ShouldBe(1);
        AddButton(cut).HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task WhenLoaded_ShowsPlaceholdersAndNoMessages()
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, SomeQualityProfiles);

        // Assert
        Alerts(cut).ShouldBeEmpty();
        RootFolderSelect(cut).QuerySelector("option")!.TextContent.ShouldBe("-- Select root folder --");
        QualityProfileSelect(cut).QuerySelector("option")!.TextContent.ShouldBe("-- Select quality profile --");
        AddButton(cut).HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task RetryAfterRecovery_LoadsAndFocusesFirstSelect()
    {
        // Arrange
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(RootFoldersFailure, SomeQualityProfiles);
        _rootFolders.Handle(Arg.Any<GetRadarrRootFoldersQuery>(), Arg.Any<CancellationToken>()).Returns(SomeRootFolders);

        // Act
        await cut.Find("button.dialog-button:not(.dialog-button--primary)").ClickAsync(new());

        // Assert
        Alerts(cut).ShouldBeEmpty();
        RootFolderSelect(cut).HasAttribute("disabled").ShouldBeFalse();
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public async Task SubmitWhenRadarrUnreachable_ShowsSubmitMessageAndKeepsConfirmEnabled()
    {
        // Arrange
        _addHandler.Handle(Arg.Any<AddProgramToRadarrCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(RadarrErrors.Unreachable));
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, SomeQualityProfiles);
        await RootFolderSelect(cut).ChangeAsync(new() { Value = "1" });
        await QualityProfileSelect(cut).ChangeAsync(new() { Value = "7" });

        // Act
        await AddButton(cut).ClickAsync(new());

        // Assert
        Alerts(cut).ShouldBe(["Could not connect to Radarr. Check that Radarr is running, then try again."]);
        ButtonLabels(cut).ShouldNotContain("Reload");
        AddButton(cut).HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task SubmitWithStaleRootFolder_ShowsReloadPrompt()
    {
        // Arrange
        _addHandler.Handle(Arg.Any<AddProgramToRadarrCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(RadarrErrors.InvalidRootFolderPath));
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, SomeQualityProfiles);
        await RootFolderSelect(cut).ChangeAsync(new() { Value = "1" });
        await QualityProfileSelect(cut).ChangeAsync(new() { Value = "7" });

        // Act
        await AddButton(cut).ClickAsync(new());

        // Assert
        Alerts(cut).ShouldBe(["The selected root folder is no longer in Radarr. Reload and choose another."]);
        ButtonLabels(cut).ShouldContain("Reload");
        AddButton(cut).HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task WhenOpened_TitlesTheDialogWithTheTmdbTitleAndYear_AndExplainsTheAdd()
    {
        // Act
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, SomeQualityProfiles);

        // Assert
        cut.Find("h2").TextContent.Trim().ShouldBe("Add The Family Stone (2005) to Radarr");
        cut.Find(".radarr-add-note").TextContent.Trim()
            .ShouldBe("Added monitored, without an indexer search. Ruvarr downloads it from RÚV.");
        ButtonLabels(cut).ShouldBe(["Add", "Cancel"]);
    }

    [Fact]
    public async Task SubmitWithSelection_SendsTheChosenRootFolderPathAndQualityProfile_AndReportsCompletion()
    {
        // Arrange
        bool completed = false;
        _addHandler.Handle(Arg.Any<AddProgramToRadarrCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        _rootFolders.Handle(Arg.Any<GetRadarrRootFoldersQuery>(), Arg.Any<CancellationToken>()).Returns(SomeRootFolders);
        _qualityProfiles.Handle(Arg.Any<GetRadarrQualityProfilesQuery>(), Arg.Any<CancellationToken>()).Returns(SomeQualityProfiles);
        IRenderedComponent<AddToRadarrDialog> cut = Render<AddToRadarrDialog>(p => p.Add(d => d.OnAddComplete, () => completed = true));
        await cut.InvokeAsync(() => cut.Instance.OpenAsync(ruvId: 5, title: "The Family Stone", year: 2005));
        await RootFolderSelect(cut).ChangeAsync(new() { Value = "1" });
        await QualityProfileSelect(cut).ChangeAsync(new() { Value = "7" });

        // Act
        await AddButton(cut).ClickAsync(new());

        // Assert
        await _addHandler.Received(1).Handle(
            new AddProgramToRadarrCommand(5, 7, "/data/media/movies"), Arg.Any<CancellationToken>());
        completed.ShouldBeTrue();
    }

    [Fact]
    public async Task SubmitWhenRadarrRejectsTheAdd_ShowsTheAddFailedMessageWithoutReload()
    {
        // Arrange
        _addHandler.Handle(Arg.Any<AddProgramToRadarrCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(RadarrErrors.AddMovieFailed));
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, SomeQualityProfiles);
        await RootFolderSelect(cut).ChangeAsync(new() { Value = "1" });
        await QualityProfileSelect(cut).ChangeAsync(new() { Value = "7" });

        // Act
        await AddButton(cut).ClickAsync(new());

        // Assert
        Alerts(cut).ShouldBe(["Radarr did not add the movie. It may already be in Radarr; reload the page, or try again."]);
        ButtonLabels(cut).ShouldNotContain("Reload");
    }

    [Fact]
    public async Task SubmitWithStaleQualityProfile_ShowsReloadPrompt()
    {
        // Arrange
        _addHandler.Handle(Arg.Any<AddProgramToRadarrCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(RadarrErrors.InvalidQualityProfileId));
        IRenderedComponent<AddToRadarrDialog> cut = await OpenAsync(SomeRootFolders, SomeQualityProfiles);
        await RootFolderSelect(cut).ChangeAsync(new() { Value = "1" });
        await QualityProfileSelect(cut).ChangeAsync(new() { Value = "7" });

        // Act
        await AddButton(cut).ClickAsync(new());

        // Assert
        Alerts(cut).ShouldBe(["The selected quality profile is no longer in Radarr. Reload and choose another."]);
        ButtonLabels(cut).ShouldContain("Reload");
    }
}
