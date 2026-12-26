using System.Collections.ObjectModel;

namespace Ruvarr.Components.Lists;

/// <summary>How a list orders its rows: one column and a direction, or none for the normal order.</summary>
public sealed class ListSort<TColumn> where TColumn : struct, Enum
{
    public TColumn? Column { get; private set; }

    public bool Descending { get; private set; }

    public bool IsSorted => Column is not null;

    public bool IsSortedBy(TColumn column) => Column is { } current && current.Equals(column);

    /// <summary>Ascending, then descending, then off. A different column starts again at ascending.</summary>
    public void Cycle(TColumn column)
    {
        if (!IsSortedBy(column))
        {
            Column = column;
            Descending = false;
        }
        else if (!Descending)
        {
            Descending = true;
        }
        else
        {
            Clear();
        }
    }

    /// <summary>Picks a column ascending, or null for the normal order.</summary>
    public void Select(TColumn? column)
    {
        Column = column;
        Descending = false;
    }

    public void Reverse()
    {
        if (IsSorted)
        {
            Descending = !Descending;
        }
    }

    public void Clear()
    {
        Column = null;
        Descending = false;
    }

    public string NextAction(TColumn column)
    {
        if (!IsSortedBy(column))
        {
            return "Sort ascending";
        }

        return Descending ? "Clear sorting" : "Sort descending";
    }

    /// <summary>Stable sort over the rows' normal order; rows with no value in the column come last in both directions.</summary>
    public ReadOnlyCollection<TRow> Apply<TRow>(IReadOnlyList<TRow> rows, Func<TColumn, ListSortKey<TRow>> keys)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(keys);
        if (Column is not { } column)
        {
            return new([.. rows]);
        }

        ListSortKey<TRow> key = keys(column);
        // Rows with no value are all equal, so they keep their normal order.
        Comparison<TRow> compare = (a, b) =>
        {
            if (!key.HasValue(a) || !key.HasValue(b))
            {
                return 0;
            }

            return Descending ? key.Compare(b, a) : key.Compare(a, b);
        };
        return new([.. rows
            .OrderBy(r => key.HasValue(r) ? 0 : 1)
            .ThenBy(r => r, Comparer<TRow>.Create(compare))]);
    }
}

public sealed class ListSortKey<TRow>(Func<TRow, bool> hasValue, Comparison<TRow> compare)
{
    public Func<TRow, bool> HasValue { get; } = hasValue;

    public Comparison<TRow> Compare { get; } = compare;
}

public static class ListSortKey
{
    /// <summary>A key where <paramref name="hasValue"/> decides whether the row has a value at all.</summary>
    public static ListSortKey<TRow> By<TRow, TKey>(Func<TRow, TKey> key, IComparer<TKey>? comparer = null, Func<TRow, bool>? hasValue = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        IComparer<TKey> keyComparer = comparer ?? Comparer<TKey>.Default;
        return new(hasValue ?? (_ => true), (a, b) => keyComparer.Compare(key(a), key(b)));
    }
}
