namespace Ruvarr.UnitTests;

// Background event loops change state no render reports, so tests poll for it.
internal static class Poll
{
    public static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
