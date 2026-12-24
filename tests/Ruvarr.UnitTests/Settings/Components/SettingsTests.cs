using System.Text;
using System.Threading.Channels;

using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.Settings.Commands.SaveSettings;
using Ruvarr.Settings.Queries.GetDistinctChannels;
using Ruvarr.Settings.Queries.GetSettings;
using Ruvarr.Settings.Queries.TestSonarrConnection;
using Ruvarr.SonarrFolderCheck;

using Shouldly;

namespace Ruvarr.UnitTests.Settings.Components;

public sealed class SettingsTests : BunitContext
{
    private readonly SonarrFolderCheckHealth _folderCheck = new();
    private readonly Channel<SonarrFolderCheckedEvent> _folderCheckedEvents = Channel.CreateUnbounded<SonarrFolderCheckedEvent>();
    private readonly RadarrFolderCheckHealth _radarrFolderCheck = new();
    private readonly Channel<RadarrFolderCheckedEvent> _radarrFolderCheckedEvents = Channel.CreateUnbounded<RadarrFolderCheckedEvent>();

    public SettingsTests()
    {
        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster.Subscribe<SonarrFolderCheckedEvent>(Arg.Any<CancellationToken>())
            .Returns(call => _folderCheckedEvents.Reader.ReadAllAsync(call.Arg<CancellationToken>()));
        broadcaster.Subscribe<RadarrFolderCheckedEvent>(Arg.Any<CancellationToken>())
            .Returns(call => _radarrFolderCheckedEvents.Reader.ReadAllAsync(call.Arg<CancellationToken>()));
        Services.AddSingleton(broadcaster);
        Services.AddSingleton(_folderCheck);
        Services.AddSingleton(_radarrFolderCheck);
        JSInterop.SetupVoid("setUnsavedGuard", _ => true).SetVoidResult();
    }

    [Fact]
    public void SetsTheBrowserTabTitle()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);
        JSInterop.Setup<string>("Blazor._internal.PageTitle.getAndRemoveExistingTitle").SetResult("");
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();

        // Act
        Render<Ruvarr.Settings.Settings>();

        // Assert
        head.WaitForAssertion(() => head.Find("title").TextContent.ShouldBe("Settings · Ruvarr"));
    }

    [Fact]
    public void RendersExistingIgnoredChannelsAsTags()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = ["RUV1", "RUV2"], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["RUV1", "RUV2", "RUV3"]);

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(2);
        tags[0].TextContent.ShouldContain("RUV1");
        tags[1].TextContent.ShouldContain("RUV2");
    }

    [Fact]
    public async Task AddsChannelViaDropdownAndButton()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["ChannelA", "ChannelB"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement select = cut.Find("select[aria-label='Available channels']");
        await select.ChangeAsync(new ChangeEventArgs { Value = "ChannelA" });
        await cut.Find("button.add-channel-button").ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
        tags[0].TextContent.ShouldContain("ChannelA");

        IReadOnlyList<IElement> options = cut.FindAll("select[aria-label='Available channels'] option:not([disabled])");
        options.Count.ShouldBe(1);
        options[0].TextContent.ShouldContain("ChannelB");
    }

    [Fact]
    public async Task RemovesChannelWhenRemoveButtonClicked()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = ["RUV1", "RUV2"], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["RUV1", "RUV2", "RUV3"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement removeButton = cut.Find("button[aria-label='Remove RUV1']");
        await removeButton.ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
        tags[0].TextContent.ShouldContain("RUV2");
    }

    [Fact]
    public void DisablesDropdownWhenAllChannelsIgnored()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = ["RUV1", "RUV2"], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["RUV1", "RUV2"]);

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        IElement select = cut.Find("select[aria-label='Available channels']");
        select.HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task RemovedChannelReappearsInDropdown()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = ["RUV1"], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["RUV1", "RUV2"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement removeButton = cut.Find("button[aria-label='Remove RUV1']");
        await removeButton.ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> options = cut.FindAll("select[aria-label='Available channels'] option:not([disabled])");
        options.Count.ShouldBe(2);
        options.ShouldContain(o => o.TextContent.Contains("RUV1"));
        options.ShouldContain(o => o.TextContent.Contains("RUV2"));
    }

    [Fact]
    public async Task RemovedChannelReappearsInDropdownEvenWhenNotInDatabase()
    {
        // Arrange — ignored channel "RUV Aukaras" has no programs in the DB,
        // so GetDistinctChannels does not return it
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = ["RUV Aukaras", "RUV2"], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["RUV1"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act — remove "RUV Aukaras" from the ignored list
        IElement removeButton = cut.Find("button[aria-label='Remove RUV Aukaras']");
        await removeButton.ClickAsync(new MouseEventArgs());

        // Assert — "RUV Aukaras" should appear in the dropdown alongside "RUV1"
        IReadOnlyList<IElement> options = cut.FindAll("select[aria-label='Available channels'] option:not([disabled])");
        options.Count.ShouldBe(2);
        options.ShouldContain(o => o.TextContent.Contains("RUV Aukaras"));
        options.ShouldContain(o => o.TextContent.Contains("RUV1"));

        // "RUV2" is still ignored, so it should not be in the dropdown
        options.ShouldNotContain(o => o.TextContent.Contains("RUV2"));
    }

    [Fact]
    public void RendersExistingIgnoredProgramsAsTags()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = ["Fréttir", "Kastljós"] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(2);
        tags[0].TextContent.ShouldContain("Fréttir");
        tags[1].TextContent.ShouldContain("Kastljós");
    }

    [Fact]
    public async Task AddsProgramViaTextInputAndButton()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "New Program" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
        tags[0].TextContent.ShouldContain("New Program");
    }

    [Fact]
    public async Task RemovesProgramWhenRemoveButtonClicked()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = ["Fréttir", "Kastljós"] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement removeButton = cut.Find("button[aria-label='Remove Fréttir']");
        await removeButton.ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
        tags[0].TextContent.ShouldContain("Kastljós");
    }

    [Fact]
    public async Task DoesNotAddDuplicateProgramCaseInsensitive()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = ["Fréttir"] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "fréttir" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ShowsErrorWhenAddingDuplicateProgram()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = ["Fréttir"] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "fréttir" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Assert
        IElement error = cut.Find(".field-error");
        error.TextContent.ShouldContain("Already ignored");
    }

    [Fact]
    public async Task ClearsDuplicateErrorWhenInputChanges()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = ["Fréttir"] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "fréttir" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Act
        await input.InputAsync(new ChangeEventArgs { Value = "Something else" });

        // Assert
        cut.FindAll(".field-error").Count.ShouldBe(0);
    }

    [Fact]
    public async Task DoesNotAddNfdProgramWhenNfcEntryExists()
    {
        // Arrange
        // NFC stored entry: "Fr\u00e9ttir" with composed \u00e9 (U+00E9)
        // NFD typed input: e(U+0065) + combiningAcute(U+0301)
        // Constructed at runtime so editor tools cannot collapse decomposed form.
        string nfdInput = "Fr" + "e" + "\u0301" + "ttir";
        nfdInput.IsNormalized(NormalizationForm.FormC).ShouldBeFalse();

        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = ["Fr\u00e9ttir"] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = nfdInput });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
        IElement error = cut.Find(".field-error");
        error.TextContent.ShouldContain("Already ignored");
    }

    [Fact]
    public async Task DoesNotAddNfcProgramWhenNfdEntryExists()
    {
        // Arrange
        // NFD stored entry: e(U+0065) + combiningAcute(U+0301)
        // NFC typed input: "Fr\u00e9ttir" with composed \u00e9 (U+00E9)
        // Constructed at runtime so editor tools cannot collapse decomposed form.
        string nfdStored = "Fr" + "e" + "\u0301" + "ttir";
        nfdStored.IsNormalized(NormalizationForm.FormC).ShouldBeFalse();

        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [nfdStored] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "Fr\u00e9ttir" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Assert
        IReadOnlyList<IElement> tags = cut.FindAll("[role='listitem']");
        tags.Count.ShouldBe(1);
        IElement error = cut.Find(".field-error");
        error.TextContent.ShouldContain("Already ignored");
    }

    [Fact]
    public async Task ShowsConfirmationWhenSavingWithNewlyIgnoredPrograms()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "New Show" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find(".save-warning[role='alert']").TextContent
            .ShouldContain("Matching programs will be permanently deleted.");
    }

    [Fact]
    public async Task ShowsCombinedWarningWhenBothChannelsAndProgramsNewlyIgnored()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["NewChannel"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        IElement select = cut.Find("select[aria-label='Available channels']");
        await select.ChangeAsync(new ChangeEventArgs { Value = "NewChannel" });
        await cut.FindAll("button.add-channel-button")[0].ClickAsync(new MouseEventArgs());

        IElement input = cut.Find("input[aria-label='Program title to ignore']");
        await input.InputAsync(new ChangeEventArgs { Value = "New Show" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find(".save-warning[role='alert']").TextContent
            .ShouldContain("Programs for newly ignored channels and matching ignored programs will be permanently deleted.");
    }

    [Fact]
    public async Task ShowsConfirmationWhenSavingWithNewlyIgnoredChannels()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["NewChannel"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        IElement select = cut.Find("select[aria-label='Available channels']");
        await select.ChangeAsync(new ChangeEventArgs { Value = "NewChannel" });
        await cut.Find("button.add-channel-button").ClickAsync(new MouseEventArgs());

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find(".save-warning[role='alert']").TextContent
            .ShouldContain("permanently deleted");
        cut.Find("button.save-button--danger").TextContent
            .ShouldContain("Confirm Save");
    }

    [Fact]
    public async Task CancelSaveHidesConfirmation()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["NewChannel"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        IElement select = cut.Find("select[aria-label='Available channels']");
        await select.ChangeAsync(new ChangeEventArgs { Value = "NewChannel" });
        await cut.Find("button.add-channel-button").ClickAsync(new MouseEventArgs());
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Act
        await cut.Find("button.cancel-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.FindAll(".save-warning").Count.ShouldBe(0);
        cut.Find("button.save-button").TextContent.ShouldContain("Save Settings");
    }

    [Fact]
    public async Task SavesDirectlyWhenNoNewlyIgnoredChannels()
    {
        // Arrange
        IRequestHandler<SaveSettingsCommand> saveHandler = RegisterSaveSettingsHandler();
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = ["RUV1"], IgnoredPrograms = [] });
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["RUV1", "RUV2"]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.FindAll(".save-warning").Count.ShouldBe(0);
        await saveHandler.Received(1).Handle(Arg.Any<SaveSettingsCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SavesLoadedRadarrSettingsWithMaskedKeyUnchanged()
    {
        // Arrange
        IRequestHandler<SaveSettingsCommand> saveHandler = RegisterSaveSettingsHandler();
        RegisterGetSettingsHandler(new RuvarrSettings(RadarrBaseAddress: "http://radarr.local:7878/", RadarrApiKey: "****") { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        await saveHandler.Received(1).Handle(
            Arg.Is<SaveSettingsCommand>(c => c.RadarrBaseAddress == new Uri("http://radarr.local:7878/") && c.RadarrApiKey == "****"),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SavesBlankRadarrBaseAddressAsNoAddress(string blank)
    {
        // Arrange
        IRequestHandler<SaveSettingsCommand> saveHandler = RegisterSaveSettingsHandler();
        RegisterGetSettingsHandler(new RuvarrSettings(RadarrBaseAddress: "http://radarr.local:7878/") { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("#radarr-base-url").InputAsync(new ChangeEventArgs { Value = blank });

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        await saveHandler.Received(1).Handle(
            Arg.Is<SaveSettingsCommand>(c => c.RadarrBaseAddress == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShowsRadarrBaseAddressErrorReturnedBySave()
    {
        // Arrange
        IRequestHandler<SaveSettingsCommand> saveHandler = RegisterSaveSettingsHandler();
        saveHandler.Handle(Arg.Any<SaveSettingsCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(SettingsErrors.InvalidRadarrBaseAddress));
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("#radarr-base-url").InputAsync(new ChangeEventArgs { Value = "radarr" });

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find("#radarr-base-url-error").TextContent.ShouldBe("Radarr base address must be a valid absolute URI.");
        await saveHandler.Received(1).Handle(
            Arg.Is<SaveSettingsCommand>(c => c.RadarrBaseAddress != null && !c.RadarrBaseAddress.IsAbsoluteUri),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ShowsFolderCheckWarningFirstInDirectoriesSection_WhenCheckIsFailing()
    {
        // Arrange
        RegisterDefaultHandlers();
        _folderCheck.Record(new SonarrFolderCheckResult(SonarrFolderCheckStatus.Failing, "/downloads/tv", DateTimeOffset.UtcNow));

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        IElement heading = cut.FindAll("h2.settings-section-title").Single(h => h.TextContent == "Directories");
        IElement warning = heading.NextElementSibling!;
        warning.ClassList.ShouldContain("folder-check-warning");
        warning.QuerySelector("code.folder-check-warning__path")!.TextContent.ShouldBe("/downloads/tv");
    }

    [Theory]
    [InlineData(SonarrFolderCheckStatus.Passing)]
    [InlineData(SonarrFolderCheckStatus.Unknown)]
    public void ShowsNoFolderCheckWarning_UnlessCheckIsFailing(SonarrFolderCheckStatus status)
    {
        // Arrange
        RegisterDefaultHandlers();
        _folderCheck.Record(new SonarrFolderCheckResult(status, "/downloads/tv", DateTimeOffset.UtcNow));

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        cut.Find(".folder-check-warning").TextContent.Trim().ShouldBeEmpty();
    }

    [Fact]
    public async Task ShowsFolderCheckWarning_WhenSonarrFolderCheckedEventArrives()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        cut.Find(".folder-check-warning").TextContent.Trim().ShouldBeEmpty();

        // Act
        _folderCheck.Record(new SonarrFolderCheckResult(SonarrFolderCheckStatus.Failing, "/downloads/tv", DateTimeOffset.UtcNow));
        await _folderCheckedEvents.Writer.WriteAsync(new SonarrFolderCheckedEvent(), Xunit.TestContext.Current.CancellationToken);

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".folder-check-warning__strip").ShouldNotBeNull());
    }

    [Fact]
    public void ShowsRadarrFolderCheckWarningUnderMovieSubdirectory_WhenCheckIsFailing()
    {
        // Arrange
        RegisterDefaultHandlers();
        _radarrFolderCheck.Record(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Failing, "/downloads/movies", DateTimeOffset.UtcNow));

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        IElement movieField = cut.Find("#movie-download-dir").ParentElement!;
        IElement warning = movieField.QuerySelector(".folder-check-warning")!;
        warning.PreviousElementSibling!.Id.ShouldBe("movie-download-dir-resolved");
        warning.QuerySelector(".folder-check-warning__headline")!.TextContent.ShouldBe("Warning: Radarr can't see the movie folder");
        warning.QuerySelector("code.folder-check-warning__path")!.TextContent.ShouldBe("/downloads/movies");
    }

    [Theory]
    [InlineData(RadarrFolderCheckStatus.Passing)]
    [InlineData(RadarrFolderCheckStatus.Unknown)]
    public void ShowsNoRadarrFolderCheckWarning_UnlessCheckIsFailing(RadarrFolderCheckStatus status)
    {
        // Arrange
        RegisterDefaultHandlers();
        _radarrFolderCheck.Record(new RadarrFolderCheckResult(status, "/downloads/movies", DateTimeOffset.UtcNow));

        // Act
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Assert
        cut.Find("#movie-download-dir").ParentElement!.QuerySelector(".folder-check-warning")!.TextContent.Trim().ShouldBeEmpty();
    }

    [Fact]
    public async Task ShowsRadarrFolderCheckWarning_WhenRadarrFolderCheckedEventArrives()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        _radarrFolderCheck.Record(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Failing, "/downloads/movies", DateTimeOffset.UtcNow));
        await _radarrFolderCheckedEvents.Writer.WriteAsync(new RadarrFolderCheckedEvent(), Xunit.TestContext.Current.CancellationToken);

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("#movie-download-dir").ParentElement!.QuerySelector(".folder-check-warning__strip").ShouldNotBeNull());
    }

    private static int GuardCalls(BunitJSInterop js, bool on) =>
        js.Invocations["setUnsavedGuard"].Count(i => (bool)i.Arguments[0]! == on);

    [Fact]
    public async Task ShowsUnsavedChangesWhenATextFieldIsEdited()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        cut.FindAll(".settings-unsaved").ShouldBeEmpty();

        // Act
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = "edited" });

        // Assert
        cut.Find(".settings-unsaved").TextContent.ShouldBe("Unsaved changes");
    }

    [Fact]
    public async Task HidesUnsavedChangesWhenATextFieldIsRevertedToItsLoadedValue()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = "edited" });

        // Act
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = string.Empty });

        // Assert
        cut.FindAll(".settings-unsaved").ShouldBeEmpty();
    }

    [Fact]
    public async Task TurnsTheLeaveGuardOnWhenEditedAndOffWhenReverted()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = "edited" });
        int onAfterEdit = GuardCalls(JSInterop, on: true);
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = string.Empty });

        // Assert
        onAfterEdit.ShouldBe(1);
        GuardCalls(JSInterop, on: false).ShouldBe(1);
    }

    [Fact]
    public async Task TurnsTheLeaveGuardOffWhenDisposedWithUnsavedChanges()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = "edited" });

        // Act
        await DisposeComponentsAsync();

        // Assert
        GuardCalls(JSInterop, on: false).ShouldBe(1);
    }

    [Fact]
    public async Task TreatsSavedValuesAsTheBaselineAfterASuccessfulSave()
    {
        // Arrange
        RegisterDefaultHandlers();
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = "edited" });

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.FindAll(".settings-unsaved").ShouldBeEmpty();
        GuardCalls(JSInterop, on: false).ShouldBe(1);
    }

    [Fact]
    public async Task KeepsUnsavedChangesAfterAFailedSave()
    {
        // Arrange
        IRequestHandler<SaveSettingsCommand> saveHandler = RegisterSaveSettingsHandler();
        saveHandler.Handle(Arg.Any<SaveSettingsCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(SettingsErrors.InvalidRadarrBaseAddress));
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("#radarr-base-url").InputAsync(new ChangeEventArgs { Value = "radarr" });

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find(".settings-unsaved").TextContent.ShouldBe("Unsaved changes");
        GuardCalls(JSInterop, on: false).ShouldBe(0);
    }

    [Fact]
    public async Task ShowsTheSaveWarningInsteadOfUnsavedChangesWhileConfirmingASave()
    {
        // Arrange
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler(["NewChannel"]);
        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();
        await cut.Find("select[aria-label='Available channels']").ChangeAsync(new ChangeEventArgs { Value = "NewChannel" });
        await cut.FindAll("button.add-channel-button")[0].ClickAsync(new MouseEventArgs());

        // Act
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());

        // Assert
        cut.FindAll(".settings-unsaved").ShouldBeEmpty();
    }

    private void RegisterDefaultHandlers()
    {
        RegisterGetSettingsHandler(new RuvarrSettings { IgnoredChannels = [], IgnoredPrograms = [] });
        RegisterSaveSettingsHandler();
        RegisterTestConnectionHandler();
        RegisterGetDistinctChannelsHandler([]);
    }

    private void RegisterGetSettingsHandler(RuvarrSettings settings)
    {
        IRequestHandler<GetSettingsQuery, Result<RuvarrSettings>> handler =
            Substitute.For<IRequestHandler<GetSettingsQuery, Result<RuvarrSettings>>>();
        handler.Handle(Arg.Any<GetSettingsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new Result<RuvarrSettings>(settings));
        Services.AddSingleton(handler);

        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(settings);
        Services.AddSingleton(settingsStore);
    }

    private IRequestHandler<SaveSettingsCommand> RegisterSaveSettingsHandler()
    {
        IRequestHandler<SaveSettingsCommand> handler =
            Substitute.For<IRequestHandler<SaveSettingsCommand>>();
        handler.Handle(Arg.Any<SaveSettingsCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        Services.AddSingleton(handler);
        return handler;
    }

    private void RegisterTestConnectionHandler()
    {
        IRequestHandler<TestSonarrConnectionQuery> handler =
            Substitute.For<IRequestHandler<TestSonarrConnectionQuery>>();
        handler.Handle(Arg.Any<TestSonarrConnectionQuery>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        Services.AddSingleton(handler);
    }

    private void RegisterGetDistinctChannelsHandler(List<string> channels)
    {
        IRequestHandler<GetDistinctChannelsQuery, List<string>> handler =
            Substitute.For<IRequestHandler<GetDistinctChannelsQuery, List<string>>>();
        handler.Handle(Arg.Any<GetDistinctChannelsQuery>(), Arg.Any<CancellationToken>())
            .Returns(channels);
        Services.AddSingleton(handler);
    }
}
