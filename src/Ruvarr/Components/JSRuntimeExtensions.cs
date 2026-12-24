using Microsoft.JSInterop;

namespace Ruvarr.Components;

public static class JSRuntimeExtensions
{
    public static async ValueTask TryInvokeVoidAsync(this IJSRuntime js, string identifier, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(js);

        try
        {
            await js.InvokeVoidAsync(identifier, args);
        }
        catch (JSDisconnectedException)
        {
            // The browser tab is gone, so there is nothing left to update.
        }
    }

    public static async ValueTask<T?> TryInvokeAsync<T>(this IJSRuntime js, string identifier, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(js);

        try
        {
            return await js.InvokeAsync<T>(identifier, args);
        }
        catch (JSDisconnectedException)
        {
            // The browser tab is gone, so there is nothing left to update.
            return default;
        }
    }
}
