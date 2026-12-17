using Ruvarr.Components.Layout;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class ToastDismissalsTests
{
    [Fact]
    public void HiddenKey_IsHidden()
    {
        // Arrange
        ToastDismissals sut = new();

        // Act
        sut.Hide("download-1");

        // Assert
        sut.IsHidden("download-1").ShouldBeTrue();
    }

    [Fact]
    public void OtherKeys_StayVisible()
    {
        // Arrange
        ToastDismissals sut = new();

        // Act
        sut.Hide("download-1");

        // Assert
        sut.IsHidden("download-1:failed").ShouldBeFalse();
        sut.IsHidden("download-2").ShouldBeFalse();
    }

    [Fact]
    public void NewInstance_ForgetsHiddenKeys()
    {
        // Arrange
        new ToastDismissals().Hide("download-1");

        // Act
        ToastDismissals reloaded = new();

        // Assert
        reloaded.IsHidden("download-1").ShouldBeFalse();
    }
}
