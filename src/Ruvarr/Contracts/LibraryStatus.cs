namespace Ruvarr.Contracts;

public enum LibraryStatus
{
    Downloading,
    Pending,
    Failed,
    Exhausted,
    InLibraryViaRuvarr,
    InLibrary,
    Importing,
    Missing,
    NotTracked,
}
