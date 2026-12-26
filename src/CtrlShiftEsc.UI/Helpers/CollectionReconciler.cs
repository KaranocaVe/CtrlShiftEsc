using System.Collections.ObjectModel;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Reconciles an <see cref="ObservableCollection{T}"/> to match <paramref name="desired"/> using
/// an O(N log N) Longest Increasing Subsequence (LIS) anchor set to emit the theoretical minimum
/// number of <c>RemoveAt</c>, <c>Move</c>, and <c>Insert</c> operations instead of in-place
/// <c>Replace</c> (<c>list[i] = item</c>). When <paramref name="preserveItem"/> is supplied and
/// present in both collections, it is forced into the stationary anchor set so it is never itself
/// removed or passed as the source of a <c>Move</c>—guaranteeing Avalonia's <c>SelectionModel</c>
/// keeps <c>SelectedItem</c> and keyboard focus intact with zero null-flicker across arbitrary
/// live-sort permutations.
/// </summary>
public static class CollectionReconciler
{
    public static void Reconcile<T>(
        ObservableCollection<T> target,
        IList<T> desired,
        T? preserveItem = null)
        where T : class
    {
        int desiredCount = desired.Count;
        if (desiredCount == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }

            return;
        }

        // Fast path: already identical reference sequence (zero allocations).
        if (target.Count == desiredCount)
        {
            bool identical = true;
            for (int i = 0; i < desiredCount; i++)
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

        var desiredIndex = new Dictionary<T, int>(desiredCount, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < desiredCount; i++)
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

        int survivingCount = target.Count;
        if (survivingCount == 0)
        {
            for (int i = 0; i < desiredCount; i++)
            {
                target.Add(desired[i]);
            }

            return;
        }

        // 2. Map surviving target elements to their desired indices and locate optional preserveItem.
        var survivingDesiredIdx = new int[survivingCount];
        var inTarget = new bool[desiredCount];
        int pinCurrentIdx = -1;
        int pinDesiredIdx = -1;

        for (int i = 0; i < survivingCount; i++)
        {
            T item = target[i];
            int dIdx = desiredIndex[item];
            survivingDesiredIdx[i] = dIdx;
            inTarget[dIdx] = true;
            if (preserveItem is not null && ReferenceEquals(item, preserveItem))
            {
                pinCurrentIdx = i;
                pinDesiredIdx = dIdx;
            }
        }

        // 3. Compute the stationary anchor set (strictly increasing in both target and desired order).
        //    When preserveItem survives in both collections, compute LIS before and after the pin
        //    so preserveItem is unconditionally stationary and never moved.
        var isStationaryDesired = new bool[desiredCount];
        if (pinCurrentIdx >= 0)
        {
            MarkLis(survivingDesiredIdx, 0, pinCurrentIdx, int.MinValue, pinDesiredIdx, isStationaryDesired);
            isStationaryDesired[pinDesiredIdx] = true;
            MarkLis(survivingDesiredIdx, pinCurrentIdx + 1, survivingCount, pinDesiredIdx, int.MaxValue, isStationaryDesired);
        }
        else
        {
            MarkLis(survivingDesiredIdx, 0, survivingCount, int.MinValue, int.MaxValue, isStationaryDesired);
        }

        // 4. Right-to-left reconciliation around stationary anchors:
        //    - Stationary items are never moved; rightAnchor snaps left to each stationary item's position.
        //    - Misplaced existing items are moved directly before rightAnchor (skipping no-op moves).
        //    - Brand-new items are inserted directly at rightAnchor.
        int rightAnchor = target.Count;
        for (int d = desiredCount - 1; d >= 0; d--)
        {
            T item = desired[d];
            if (isStationaryDesired[d])
            {
                int pos = FindBackward(target, item, rightAnchor - 1);
                if (pos >= 0)
                {
                    rightAnchor = pos;
                }

                continue;
            }

            if (inTarget[d])
            {
                int oldIdx = FindReference(target, item);
                if (oldIdx < 0)
                {
                    target.Insert(rightAnchor, item);
                }
                else if (oldIdx < rightAnchor)
                {
                    int newIdx = rightAnchor - 1;
                    if (oldIdx != newIdx)
                    {
                        target.Move(oldIdx, newIdx);
                    }

                    rightAnchor = newIdx;
                }
                else
                {
                    if (oldIdx != rightAnchor)
                    {
                        target.Move(oldIdx, rightAnchor);
                    }
                }
            }
            else
            {
                target.Insert(rightAnchor, item);
            }
        }

        while (target.Count > desiredCount)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    /// <summary>
    /// Marks the Longest Increasing Subsequence (LIS) of <paramref name="seq"/> within
    /// <c>[start .. end)</c> whose values lie strictly inside <c>(minVal, maxVal)</c>.
    /// Runs in O(K log K) time.
    /// </summary>
    private static void MarkLis(
        int[] seq,
        int start,
        int end,
        int minVal,
        int maxVal,
        bool[] isStationaryDesired)
    {
        int len = end - start;
        if (len <= 0)
        {
            return;
        }

        var tailValues = new int[len];
        var tailSeqIdx = new int[len];
        var prevSeqIdx = new int[len];
        int lisLen = 0;

        for (int i = start; i < end; i++)
        {
            int val = seq[i];
            if (val <= minVal || val >= maxVal)
            {
                continue;
            }

            int lo = 0;
            int hi = lisLen;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (tailValues[mid] < val)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            int local = i - start;
            prevSeqIdx[local] = lo > 0 ? tailSeqIdx[lo - 1] : -1;
            tailValues[lo] = val;
            tailSeqIdx[lo] = i;
            if (lo == lisLen)
            {
                lisLen++;
            }
        }

        if (lisLen == 0)
        {
            return;
        }

        int cur = tailSeqIdx[lisLen - 1];
        while (cur >= 0)
        {
            isStationaryDesired[seq[cur]] = true;
            cur = prevSeqIdx[cur - start];
        }
    }

    private static int FindBackward<T>(ObservableCollection<T> list, T item, int startIndex)
        where T : class
    {
        for (int j = Math.Min(startIndex, list.Count - 1); j >= 0; j--)
        {
            if (ReferenceEquals(list[j], item))
            {
                return j;
            }
        }

        return -1;
    }

    private static int FindReference<T>(ObservableCollection<T> list, T item)
        where T : class
    {
        for (int j = 0; j < list.Count; j++)
        {
            if (ReferenceEquals(list[j], item))
            {
                return j;
            }
        }

        return -1;
    }
}
