namespace Ruvarr.Abstractions;

internal sealed class ReloadThrottle
{
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(200);

    private DateTime _last;

    public bool IsRecent => DateTime.UtcNow - _last < Window;

    public void Mark() => _last = DateTime.UtcNow;
}
