using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Programs.Components;

internal abstract record RadarrConfigLoadState
{
    private RadarrConfigLoadState()
    {
    }

    public static RadarrConfigLoadState From(
        Result<IReadOnlyList<RadarrRootFolder>> rootFolders,
        Result<IReadOnlyList<RadarrQualityProfile>> qualityProfiles)
    {
        ArgumentNullException.ThrowIfNull(rootFolders);
        ArgumentNullException.ThrowIfNull(qualityProfiles);

        if (rootFolders.IsFailure || qualityProfiles.IsFailure)
        {
            return new Unreachable();
        }

        return new Loaded(rootFolders.FromResult(), qualityProfiles.FromResult());
    }

    public sealed record Loading : RadarrConfigLoadState;

    public sealed record Unreachable : RadarrConfigLoadState;

    public sealed record Loaded(
        IReadOnlyList<RadarrRootFolder> RootFolders,
        IReadOnlyList<RadarrQualityProfile> QualityProfiles) : RadarrConfigLoadState
    {
        public bool HasNoRootFolders => RootFolders.Count == 0;

        public bool HasNoQualityProfiles => QualityProfiles.Count == 0;

        public bool IsIncomplete => HasNoRootFolders || HasNoQualityProfiles;
    }
}
