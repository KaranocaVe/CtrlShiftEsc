using System.Buffers;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// <see cref="ObservableCollection{T}"/> subclass supporting single-notification bulk resets
/// (<see cref="ResetRange"/>) so initial population, search filter clears, and major sort-order
/// switches emit 1 <see cref="NotifyCollectionChangedAction.Reset"/> instead of hundreds of
/// individual <c>Add</c>/<c>RemoveAt</c> notifications.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    private static readonly PropertyChangedEventArgs CountPropertyChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerPropertyChanged = new("Item[]");
    private static readonly NotifyCollectionChangedEventArgs ResetChanged = new(NotifyCollectionChangedAction.Reset);

    public void ResetRange(IList<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        if (Items is List<T> backingList && backingList.Capacity < items.Count)
        {
            backingList.Capacity = items.Count;
        }

        for (int i = 0; i < items.Count; i++)
        {
            Items.Add(items[i]);
        }

        OnPropertyChanged(CountPropertyChanged);
        OnPropertyChanged(IndexerPropertyChanged);
        OnCollectionChanged(ResetChanged);
    }
}

/// <summary>
/// Reconciles an <see cref="ObservableCollection{T}"/> to match <paramref name="desired"/> using
/// an O(N log N) Longest Increasing Subsequence (LIS) anchor set with pooled scratch buffers to
/// emit the theoretical minimum number of <c>RemoveAt</c>, <c>Move</c>, and <c>Insert</c>
/// operations. When <paramref name="preserveItem"/> is supplied and present in both collections,
/// it is forced into the stationary anchor set so Avalonia's <c>SelectionModel</c> keeps
/// <c>SelectedItem</c> and keyboard focus intact with zero null-flicker across live updates.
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

        // Initial bulk population (empty target -> single Reset event instead of N Add events).
        if (target.Count == 0 && target is BulkObservableCollection<T> emptyBulk && desiredCount > 8)
        {
            emptyBulk.ResetRange(desired);
            return;
        }

        var desiredIndex = new Dictionary<T, int>(desiredCount, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < desiredCount; i++)
        {
            desiredIndex[desired[i]] = i;
        }

        // If target is a BulkObservableCollection and no preserveItem survives (e.g. search filter wipe
        // or full dataset swap), count survivors first so we can issue 1 Reset instead of N RemoveAt + M Add.
        if (target is BulkObservableCollection<T> bulkTarget && target.Count > 16)
        {
            int potentialSurvivors = 0;
            bool preserveSurvives = false;
            for (int i = 0; i < target.Count; i++)
            {
                T existing = target[i];
                if (desiredIndex.ContainsKey(existing))
                {
                    potentialSurvivors++;
                    if (preserveItem is not null && ReferenceEquals(existing, preserveItem))
                    {
                        preserveSurvives = true;
                    }
                }
            }

            int removedCount = target.Count - potentialSurvivors;
            int addedCount = desiredCount - potentialSurvivors;
            int churn = removedCount + addedCount;
            int scale = Math.Max(target.Count, desiredCount);

            if (potentialSurvivors == 0 ||
                (!preserveSurvives &&
                 (potentialSurvivors * 4 < desiredCount ||
                  (removedCount > 32 && churn * 2 > scale))))
            {
                bulkTarget.ResetRange(desired);
                return;
            }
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
            if (target is BulkObservableCollection<T> bulkAfterRemove && desiredCount > 8)
            {
                bulkAfterRemove.ResetRange(desired);
                return;
            }

            for (int i = 0; i < desiredCount; i++)
            {
                target.Add(desired[i]);
            }

            return;
        }

        // 2. Map surviving target elements to their desired indices and locate optional preserveItem.
        int[] survivingDesiredIdx = ArrayPool<int>.Shared.Rent(survivingCount);
        bool[] inTarget = ArrayPool<bool>.Shared.Rent(desiredCount);
        bool[] isStationaryDesired = ArrayPool<bool>.Shared.Rent(desiredCount);
        Array.Clear(inTarget, 0, desiredCount);
        Array.Clear(isStationaryDesired, 0, desiredCount);

        try
        {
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

            // 3. Compute stationary anchor set (O(K log K) LIS with pooled arrays).
            int stationaryCount;
            if (pinCurrentIdx >= 0)
            {
                int leftLen = MarkLis(survivingDesiredIdx, 0, pinCurrentIdx, int.MinValue, pinDesiredIdx, isStationaryDesired);
                isStationaryDesired[pinDesiredIdx] = true;
                int rightLen = MarkLis(survivingDesiredIdx, pinCurrentIdx + 1, survivingCount, pinDesiredIdx, int.MaxValue, isStationaryDesired);
                stationaryCount = leftLen + 1 + rightLen;
            }
            else
            {
                stationaryCount = MarkLis(survivingDesiredIdx, 0, survivingCount, int.MinValue, int.MaxValue, isStationaryDesired);
            }

            // If no selection needs pinning and >65% of a large table would be individually moved/inserted
            // (e.g. changing sort column on 800 processes), a single Reset beats 600 Move events.
            if (pinCurrentIdx < 0 &&
                target is BulkObservableCollection<T> bulkResort &&
                desiredCount > 64 &&
                (desiredCount - stationaryCount) * 3 > desiredCount * 2)
            {
                bulkResort.ResetRange(desired);
                return;
            }

            // 4. Right-to-left reconciliation around stationary anchors:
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
        finally
        {
            ArrayPool<int>.Shared.Return(survivingDesiredIdx);
            ArrayPool<bool>.Shared.Return(inTarget);
            ArrayPool<bool>.Shared.Return(isStationaryDesired);
        }
    }

    /// <summary>
    /// Marks the Longest Increasing Subsequence (LIS) of <paramref name="seq"/> within
    /// <c>[start .. end)</c> whose values lie strictly inside <c>(minVal, maxVal)</c>.
    /// Runs in O(K log K) time with pooled scratch buffers.
    /// </summary>
    private static int MarkLis(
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
            return 0;
        }

        int[] tailValues = ArrayPool<int>.Shared.Rent(len);
        int[] tailSeqIdx = ArrayPool<int>.Shared.Rent(len);
        int[] prevSeqIdx = ArrayPool<int>.Shared.Rent(len);
        try
        {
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
                return 0;
            }

            int cur = tailSeqIdx[lisLen - 1];
            while (cur >= 0)
            {
                isStationaryDesired[seq[cur]] = true;
                cur = prevSeqIdx[cur - start];
            }

            return lisLen;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(tailValues);
            ArrayPool<int>.Shared.Return(tailSeqIdx);
            ArrayPool<int>.Shared.Return(prevSeqIdx);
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
