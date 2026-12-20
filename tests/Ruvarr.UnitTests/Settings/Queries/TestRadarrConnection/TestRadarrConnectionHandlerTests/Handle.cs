using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Settings;
using Ruvarr.Settings.Queries.TestRadarrConnection;

using Shouldly;

namespace Ruvarr.UnitTests.Settings.Queries.TestRadarrConnection.TestRadarrConnectionHandlerTests;

public sealed class Handle
{
    private readonly ISettingsStore _store = Substitute.For<ISettingsStore>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();

    public Handle()
    {
        _store.Current.Returns(RuvarrSettings.Empty);
        _radarr.TestConnectionAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
    }

    [Fact]
    public async Task TestsTypedAddressAndKeyThroughRadarrClient()
    {
        // Arrange
        TestRadarrConnectionHandler sut = new(_radarr, _store);
        TestRadarrConnectionQuery query = new("http://radarr.local:7878", "typed-key", UseStoredApiKey: false);

        // Act
        RuvarrResult result = await sut.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _radarr.Received(1).TestConnectionAsync(new Uri("http://radarr.local:7878"), "typed-key", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsClientFailure()
    {
        // Arrange
        RuvarrError failure = new(SettingsErrors.RadarrConnectionFailedCode, "Radarr responded with status code 401.");
        _radarr.TestConnectionAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(failure));
        TestRadarrConnectionHandler sut = new(_radarr, _store);
        TestRadarrConnectionQuery query = new("http://radarr.local:7878", "bad-key", UseStoredApiKey: false);

        // Act
        RuvarrResult result = await sut.Handle(query, CancellationToken.None);

        // Assert
        result.Error.ShouldBe(failure);
    }

    [Fact]
    public async Task UsesStoredApiKeyWhenUseStoredApiKeyIsTrue()
    {
        // Arrange
        _store.Current.Returns(new RuvarrSettings(RadarrApiKey: "real-radarr-key"));
        TestRadarrConnectionHandler sut = new(_radarr, _store);
        TestRadarrConnectionQuery query = new("http://radarr.local:7878", "****", UseStoredApiKey: true);

        // Act
        await sut.Handle(query, CancellationToken.None);

        // Assert
        await _radarr.Received(1).TestConnectionAsync(Arg.Any<Uri>(), "real-radarr-key", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("not-a-valid-url")]
    [InlineData("")]
    [InlineData("ftp://radarr.local:7878")]
    public async Task ReturnsInvalidBaseAddressWithoutCallingRadarrWhenAddressIsNotAbsoluteHttp(string baseAddress)
    {
        // Arrange
        TestRadarrConnectionHandler sut = new(_radarr, _store);
        TestRadarrConnectionQuery query = new(baseAddress, "key", UseStoredApiKey: false);

        // Act
        RuvarrResult result = await sut.Handle(query, CancellationToken.None);

        // Assert
        result.Error.ShouldBe(SettingsErrors.InvalidRadarrBaseAddress);
        await _radarr.DidNotReceive().TestConnectionAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
