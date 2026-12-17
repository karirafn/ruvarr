using Ruvarr.Activity;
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
    public void NewCircuitScope_ForgetsKeysHiddenInAnotherCircuit()
    {
        // Arrange
        using ServiceProvider provider = new ServiceCollection().AddActivity().BuildServiceProvider();
        using (IServiceScope firstCircuit = provider.CreateScope())
        {
            firstCircuit.ServiceProvider.GetRequiredService<ToastDismissals>().Hide("download-1");
        }

        // Act
        using IServiceScope reloadedCircuit = provider.CreateScope();
        ToastDismissals reloaded = reloadedCircuit.ServiceProvider.GetRequiredService<ToastDismissals>();

        // Assert
        reloaded.IsHidden("download-1").ShouldBeFalse();
    }

    [Fact]
    public void SameCircuitScope_SharesHiddenKeysAcrossComponents()
    {
        // Arrange
        using ServiceProvider provider = new ServiceCollection().AddActivity().BuildServiceProvider();
        using IServiceScope circuit = provider.CreateScope();
        circuit.ServiceProvider.GetRequiredService<ToastDismissals>().Hide("download-1");

        // Act
        ToastDismissals afterNavigation = circuit.ServiceProvider.GetRequiredService<ToastDismissals>();

        // Assert
        afterNavigation.IsHidden("download-1").ShouldBeTrue();
    }
}
