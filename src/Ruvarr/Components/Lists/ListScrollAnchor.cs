using System.Globalization;

using Microsoft.JSInterop;

namespace Ruvarr.Components.Lists;

/// <summary>Keeps the rows on screen in place when a reload adds, removes or re-orders rows above them.</summary>
public static class ListScrollAnchor
{
    /// <summary>
    /// Pixels to scroll by so the first on-screen row that survives the reload stays where it is,
    /// or 0 when no on-screen row survives. <paramref name="onScreenIds"/> are the rows' <c>data-id</c> values, top first.
    /// </summary>
    public static int Shift(IReadOnlyList<string>? onScreenIds, IReadOnlyList<int> oldOrder, IReadOnlyList<int> newOrder)
    {
        ArgumentNullException.ThrowIfNull(oldOrder);
        ArgumentNullException.ThrowIfNull(newOrder);
        if (onScreenIds is null || onScreenIds.Count == 0)
        {
            return 0;
        }

        Dictionary<int, int> newIndex = Index(newOrder);
        Dictionary<int, int> oldIndex = Index(oldOrder);
        foreach (string text in onScreenIds)
        {
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                && oldIndex.TryGetValue(id, out int before)
                && newIndex.TryGetValue(id, out int after))
            {
                return (after - before) * ListRow.Height;
            }
        }

        return 0;
    }

    /// <summary>The <c>data-id</c>s of the rows on screen, or none when the list is at the top or the script fails.</summary>
    public static async Task<IReadOnlyList<string>> RowsOnScreenAsync(IJSRuntime js)
    {
        ArgumentNullException.ThrowIfNull(js);
        try
        {
            return await js.TryInvokeAsync<string[]>("listRowsOnScreen", ListRow.Height) ?? [];
        }
        catch (JSException)
        {
            // Without the rows on screen the reload simply does not hold the position.
            return [];
        }
    }

    /// <summary>Asks the browser to scroll by <paramref name="px"/> as the next render lands, so no frame shows the rows moved.</summary>
    public static async Task ShiftOnRenderAsync(IJSRuntime js, int px)
    {
        ArgumentNullException.ThrowIfNull(js);
        if (px == 0)
        {
            return;
        }

        try
        {
            await js.TryInvokeVoidAsync("shiftListOnRender", px);
        }
        catch (JSException)
        {
            // The reload still renders; only the position is not held.
        }
    }

    private static Dictionary<int, int> Index(IReadOnlyList<int> order)
    {
        Dictionary<int, int> index = new(order.Count);
        for (int i = 0; i < order.Count; i++)
        {
            index.TryAdd(order[i], i);
        }

        return index;
    }
}
