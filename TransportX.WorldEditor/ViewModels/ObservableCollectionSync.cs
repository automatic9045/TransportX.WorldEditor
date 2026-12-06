using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Threading;

namespace TransportX.WorldEditor.ViewModels;

/// <summary>
/// Synchronizes UI-bound <see cref="ObservableCollection{T}"/> instances in-place so that
/// controls such as <c>ComboBox</c> retain their selected item without transient resets.
/// </summary>
internal static class ObservableCollectionSync
{
    private sealed class SyncVersionBox
    {
        public int Version;
    }

    private static readonly ConditionalWeakTable<ObservableCollection<string>, SyncVersionBox> Versions = new();

    public static void SyncStrings(ObservableCollection<string> target, IReadOnlyList<string> next, bool deferOnUiThread = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(next);

        SyncVersionBox box = Versions.GetOrCreateValue(target);
        int myVersion = ++box.Version;

        if (target.SequenceEqual(next, StringComparer.Ordinal))
        {
            return;
        }

        if (deferOnUiThread && Application.Current is not null && Dispatcher.UIThread.CheckAccess())
        {
            List<string> snapshot = [.. next];
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (Versions.TryGetValue(target, out SyncVersionBox? currentBox) && currentBox.Version == myVersion)
                    {
                        SyncStringsImmediate(target, snapshot);
                    }
                },
                DispatcherPriority.Background);
            return;
        }

        SyncStringsImmediate(target, next);
    }

    public static void RunDeferredOnUiThreadIfActive(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Application.Current is not null && Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
            return;
        }

        action();
    }

    private static void SyncStringsImmediate(ObservableCollection<string> target, IReadOnlyList<string> next)
    {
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
