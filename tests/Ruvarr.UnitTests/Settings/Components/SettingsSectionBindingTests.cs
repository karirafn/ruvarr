using System.Threading.Channels;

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
using Ruvarr.Settings.Queries.TestRadarrConnection;
using Ruvarr.Settings.Queries.TestSonarrConnection;
using Ruvarr.SonarrFolderCheck;

using Shouldly;

namespace Ruvarr.UnitTests.Settings.Components;

public sealed class SettingsSectionBindingTests : BunitContext
{
    [Fact]
    public async Task SaveCarriesValuesEditedInEverySection()
    {
        // Arrange
        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster.Subscribe<SonarrFolderCheckedEvent>(Arg.Any<CancellationToken>())
            .Returns(call => Channel.CreateUnbounded<SonarrFolderCheckedEvent>().Reader.ReadAllAsync(call.Arg<CancellationToken>()));
        broadcaster.Subscribe<RadarrFolderCheckedEvent>(Arg.Any<CancellationToken>())
            .Returns(call => Channel.CreateUnbounded<RadarrFolderCheckedEvent>().Reader.ReadAllAsync(call.Arg<CancellationToken>()));
        Services.AddSingleton(broadcaster);
        Services.AddSingleton(new SonarrFolderCheckHealth());
        Services.AddSingleton(new RadarrFolderCheckHealth());

        RuvarrSettings settings = new() { IgnoredChannels = [], IgnoredPrograms = [] };
        IRequestHandler<GetSettingsQuery, Result<RuvarrSettings>> getSettings =
            Substitute.For<IRequestHandler<GetSettingsQuery, Result<RuvarrSettings>>>();
        getSettings.Handle(Arg.Any<GetSettingsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new Result<RuvarrSettings>(settings));
        Services.AddSingleton(getSettings);
        ISettingsStore store = Substitute.For<ISettingsStore>();
        store.Current.Returns(settings);
        Services.AddSingleton(store);
        IRequestHandler<GetDistinctChannelsQuery, List<string>> channels =
            Substitute.For<IRequestHandler<GetDistinctChannelsQuery, List<string>>>();
        channels.Handle(Arg.Any<GetDistinctChannelsQuery>(), Arg.Any<CancellationToken>()).Returns(["ChannelA"]);
        Services.AddSingleton(channels);
        Services.AddSingleton(Substitute.For<IRequestHandler<TestSonarrConnectionQuery>>());
        Services.AddSingleton(Substitute.For<IRequestHandler<TestRadarrConnectionQuery>>());
        IRequestHandler<SaveSettingsCommand> saveHandler = Substitute.For<IRequestHandler<SaveSettingsCommand>>();
        saveHandler.Handle(Arg.Any<SaveSettingsCommand>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        Services.AddSingleton(saveHandler);

        JSInterop.SetupVoid("setUnsavedGuard", _ => true).SetVoidResult();

        IRenderedComponent<Ruvarr.Settings.Settings> cut = Render<Ruvarr.Settings.Settings>();

        // Act
        await cut.Find("#sonarr-base-url").InputAsync(new ChangeEventArgs { Value = "http://sonarr.test/" });
        await cut.Find("#radarr-base-url").InputAsync(new ChangeEventArgs { Value = "http://radarr.test:7878/" });
        await cut.Find("#radarr-api-key").InputAsync(new ChangeEventArgs { Value = "radarr-edited" });
        await cut.Find("#tvdb-api-key").InputAsync(new ChangeEventArgs { Value = "tvdb-edited" });
        await cut.Find("#tmdb-api-key").InputAsync(new ChangeEventArgs { Value = "tmdb-edited" });
        await cut.Find("#episode-download-dir").InputAsync(new ChangeEventArgs { Value = "episodes-edited" });
        await cut.Find("#movie-download-dir").InputAsync(new ChangeEventArgs { Value = "movies-edited" });
        await cut.Find("select[aria-label='Available channels']").ChangeAsync(new ChangeEventArgs { Value = "ChannelA" });
        await cut.Find("button.add-channel-button").ClickAsync(new MouseEventArgs());
        await cut.Find("input[aria-label='Program title to ignore']").InputAsync(new ChangeEventArgs { Value = "Program X" });
        await cut.FindAll("button.add-channel-button")[1].ClickAsync(new MouseEventArgs());
        await cut.Find("button.save-button").ClickAsync(new MouseEventArgs());
        await cut.Find("button.save-button--danger").ClickAsync(new MouseEventArgs());

        // Assert
        SaveSettingsCommand sent = (SaveSettingsCommand)saveHandler.ReceivedCalls().Single().GetArguments()[0]!;
        sent.SonarrBaseAddress.ShouldBe(new Uri("http://sonarr.test/"));
        sent.RadarrBaseAddress.ShouldBe(new Uri("http://radarr.test:7878/"));
        sent.RadarrApiKey.ShouldBe("radarr-edited");
        sent.TvdbApiKey.ShouldBe("tvdb-edited");
        sent.TmdbApiKey.ShouldBe("tmdb-edited");
        sent.EpisodeDownloadDirectory.ShouldBe("episodes-edited");
        sent.MovieDownloadDirectory.ShouldBe("movies-edited");
        sent.IgnoredChannels.ShouldBe(["ChannelA"]);
        sent.IgnoredPrograms.ShouldBe(["Program X"]);
    }
}
