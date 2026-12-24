using Ruvarr.Contracts;

namespace Ruvarr.Movies.Filters;

public enum LibraryStatusFilter
{
    All,
    InLibrary,
    Downloading,
    Failed,
    Missing,
    NotTracked
}

internal static class LibraryStatusFilterExtensions
{
    // All keeps rows with no status too; every other option selects by the status the row displays.
    public static bool Includes(this LibraryStatusFilter filter, LibraryStatusView? status) => filter switch
    {
        LibraryStatusFilter.All => true,
        LibraryStatusFilter.InLibrary => status?.Status is LibraryStatus.InLibrary or LibraryStatus.InLibraryViaRuvarr,
        LibraryStatusFilter.Downloading => status?.Status is LibraryStatus.Downloading or LibraryStatus.Pending or LibraryStatus.Importing,
        LibraryStatusFilter.Failed => status?.Status is LibraryStatus.Failed or LibraryStatus.Exhausted,
        LibraryStatusFilter.Missing => status?.Status is LibraryStatus.Missing,
        LibraryStatusFilter.NotTracked => status?.Status is LibraryStatus.NotTracked,
        _ => throw new ArgumentOutOfRangeException(nameof(filter), filter, null),
    };
}
