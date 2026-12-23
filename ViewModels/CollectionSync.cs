using System.Collections.ObjectModel;

namespace Zonix.ViewModels;

internal static class CollectionSync
{
    /// <summary>
    /// Makes a list match the latest data by adding, moving and removing only what changed.
    /// Cards that stay are kept, so a slider you are dragging is never replaced.
    /// </summary>
    public static void SyncWith<TItem, TData>(
        this ObservableCollection<TItem> items,
        IReadOnlyList<TData> latest,
        Func<TItem, string> itemKey,
        Func<TData, string> dataKey,
        Func<TData, TItem> create,
        Action<TItem, TData> update)
    {
        var wanted = latest.Select(dataKey).ToHashSet();
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(itemKey(items[i])))
                items.RemoveAt(i);
        }

        for (var i = 0; i < latest.Count; i++)
        {
            var key = dataKey(latest[i]);
            var current = i;
            while (current < items.Count && itemKey(items[current]) != key)
                current++;

            if (current == items.Count)
                items.Insert(i, create(latest[i]));
            else if (current != i)
                items.Move(current, i);

            update(items[i], latest[i]);
        }
    }
}
