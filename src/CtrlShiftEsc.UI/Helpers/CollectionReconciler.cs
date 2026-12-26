using System.Collections.ObjectModel;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Reconciles an <see cref="ObservableCollection{T}"/> to match <paramref name="desired"/> using
/// minimal <c>RemoveAt</c>, <c>Move</c>, and <c>Insert</c> operations instead of in-place
/// <c>Replace</c> (<c>list[i] = item</c>). When <paramref name="preserveItem"/> is supplied and
/// present in both collections, other items are moved around it so <paramref name="preserveItem"/>
/// is never itself removed or passed as the source of a <c>Move</c>—guaranteeing Avalonia's
/// <c>SelectionModel</c> keeps <c>SelectedItem</c> and keyboard focus intact with zero null-flicker
/// across arbitrary live-sort permutations.
/// </summary>
public static class CollectionReconciler
{
    public static void Reconcile<T>(
        ObservableCollection<T> target,
        IList<T> desired,
        T? preserveItem = null)
        where T : class
    {
        if (desired.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }

            return;
        }

        // Fast path: already identical reference sequence.
        if (target.Count == desired.Count)
        {
            bool identical = true;
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(target[i], desired[i]))
                {
                    identical = false;
                    break;
                }
            }

            if (identical)
            {
                return;
            }
        }

        var desiredIndex = new Dictionary<T, int>(desired.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < desired.Count; i++)
        {
            desiredIndex[desired[i]] = i;
        }

        // 1. Remove items no longer in desired (back-to-front to avoid shifting).
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredIndex.ContainsKey(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        // 2. If a selected/pinned item survives in both collections, reposition other items
        //    around it without ever calling Move(preserveIdx, ...) on the pinned item itself.
        int pinDesiredIdx = -1;
        int pinCurrentIdx = -1;
        if (preserveItem is not null && desiredIndex.TryGetValue(preserveItem, out pinDesiredIdx))
        {
            for (int i = 0; i < target.Count; i++)
            {
                if (ReferenceEquals(target[i], preserveItem))
                {
                    pinCurrentIdx = i;
                    break;
                }
            }
        }

        if (pinCurrentIdx >= 0 && pinDesiredIdx >= 0)
        {
            // Move any item currently before the pin that belongs after the pin to the tail.
            for (int k = pinCurrentIdx - 1; k >= 0; k--)
            {
                if (desiredIndex[target[k]] > pinDesiredIdx)
                {
                    target.Move(k, target.Count - 1);
                    pinCurrentIdx--;
                }
            }

            // Place all items belonging before the pin into [0 .. pinDesiredIdx - 1].
            for (int i = 0; i < pinDesiredIdx; i++)
            {
                T item = desired[i];
                if (i < pinCurrentIdx && ReferenceEquals(target[i], item))
                {
                    continue;
                }

                int existingIdx = FindReference(target, item, startIndex: i);
                if (existingIdx >= 0 && existingIdx != pinCurrentIdx)
                {
                    target.Move(existingIdx, i);
                    if (existingIdx > pinCurrentIdx)
                    {
                        pinCurrentIdx++;
                    }
                }
                else
                {
                    target.Insert(i, item);
                    pinCurrentIdx++;
                }
            }

            // Place all items belonging after the pin into [pinDesiredIdx + 1 .. desired.Count - 1].
            for (int i = pinDesiredIdx + 1; i < desired.Count; i++)
            {
                T item = desired[i];
                if (i < target.Count && ReferenceEquals(target[i], item))
                {
                    continue;
                }

                int existingIdx = FindReference(target, item, startIndex: i + 1);
                if (existingIdx >= 0)
                {
                    target.Move(existingIdx, i);
                }
                else
                {
                    target.Insert(i, item);
                }
            }
        }
        else
        {
            // Standard alignment via Move / Insert when no pinned item exists in target.
            for (int i = 0; i < desired.Count; i++)
            {
                T item = desired[i];
                if (i < target.Count && ReferenceEquals(target[i], item))
                {
                    continue;
                }

                int existingIdx = FindReference(target, item, startIndex: i + 1);
                if (existingIdx >= 0)
                {
                    target.Move(existingIdx, i);
                }
                else
                {
                    target.Insert(i, item);
                }
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static int FindReference<T>(ObservableCollection<T> list, T item, int startIndex)
        where T : class
    {
        for (int j = startIndex; j < list.Count; j++)
        {
            if (ReferenceEquals(list[j], item))
            {
                return j;
            }
        }

        return -1;
    }
}
