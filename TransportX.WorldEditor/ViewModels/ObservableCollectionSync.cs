using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace TransportX.WorldEditor.ViewModels;

/// <summary>
/// Synchronizes UI-bound <see cref="ObservableCollection{T}"/> instances in-place so that
/// controls such as <c>ComboBox</c> retain their selected item without transient resets.
/// </summary>
internal static class ObservableCollectionSync
{
    public static void SyncStrings(ObservableCollection<string> target, IReadOnlyList<string> next)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(next);

        if (target.SequenceEqual(next, StringComparer.Ordinal))
        {
            return;
        }

        for (int i = target.Count - 1; 0 <= i; i--)
        {
            if (!next.Contains(target[i], StringComparer.Ordinal))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < next.Count; i++)
        {
            string desired = next[i];
            int currentIdx = -1;
            for (int j = i; j < target.Count; j++)
            {
                if (string.Equals(target[j], desired, StringComparison.Ordinal))
                {
                    currentIdx = j;
                    break;
                }
            }

            if (currentIdx == i)
            {
                continue;
            }

            if (0 <= currentIdx)
            {
                target.Move(currentIdx, i);
            }
            else
            {
                target.Insert(i, desired);
            }
        }
    }
}
