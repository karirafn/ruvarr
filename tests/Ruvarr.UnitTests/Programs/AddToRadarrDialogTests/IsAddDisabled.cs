using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.AddToRadarrDialogTests;

public sealed class IsAddDisabled
{
    private static readonly RadarrConfigLoadState Loaded = new RadarrConfigLoadState.Loaded(
        [new RadarrRootFolder(1, "/data/media/movies")],
        [new RadarrQualityProfile(1, "HD-1080p")]);

    [Fact]
    public void ReturnsTrueWhenLoading()
    {
        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            new RadarrConfigLoadState.Loading(), isSubmitting: false, selectedRootFolderId: 1, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenIsSubmitting()
    {
        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            Loaded, isSubmitting: true, selectedRootFolderId: 1, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenUnreachable()
    {
        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            new RadarrConfigLoadState.Unreachable(), isSubmitting: false, selectedRootFolderId: 1, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenLoadedWithNoRootFolders()
    {
        // Arrange
        RadarrConfigLoadState state = new RadarrConfigLoadState.Loaded([], [new RadarrQualityProfile(1, "HD-1080p")]);

        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            state, isSubmitting: false, selectedRootFolderId: 1, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenLoadedWithNoQualityProfiles()
    {
        // Arrange
        RadarrConfigLoadState state = new RadarrConfigLoadState.Loaded([new RadarrRootFolder(1, "/data/media/movies")], []);

        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            state, isSubmitting: false, selectedRootFolderId: 1, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenSelectedRootFolderIdIsNull()
    {
        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            Loaded, isSubmitting: false, selectedRootFolderId: null, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenSelectedQualityProfileIdIsNull()
    {
        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            Loaded, isSubmitting: false, selectedRootFolderId: 1, selectedQualityProfileId: null);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalseWhenLoadedAndBothSelected()
    {
        // Act
        bool result = AddToRadarrDialog.IsAddDisabled(
            Loaded, isSubmitting: false, selectedRootFolderId: 1, selectedQualityProfileId: 1);

        // Assert
        result.ShouldBeFalse();
    }
}
