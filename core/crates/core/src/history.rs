use std::collections::VecDeque;

use serde::{Deserialize, Serialize};

/// Default ring capacity: 61 samples (60-second window plus current sample at 1 Hz).
pub const DEFAULT_HISTORY_CAPACITY: usize = 61;

/// Bounded ring buffer storing historical telemetry points with explicit `None` gap markers
/// for sleep/wake discontinuities or sampling pauses.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct HistoryRing<T> {
    capacity: usize,
    samples: VecDeque<Option<T>>,
}

impl<T> HistoryRing<T> {
    /// Creates a new bounded ring with at least 1 slot.
    #[must_use]
    pub fn new(capacity: usize) -> Self {
        let cap = capacity.max(1);
        Self {
            capacity: cap,
            samples: VecDeque::with_capacity(cap),
        }
    }

    /// Creates a ring with [`DEFAULT_HISTORY_CAPACITY`] (61 samples).
    #[must_use]
    pub fn with_default_capacity() -> Self {
        Self::new(DEFAULT_HISTORY_CAPACITY)
    }

    /// Appends a concrete sample, evicting the oldest entry if at capacity.
    pub fn push(&mut self, value: T) {
        self.push_entry(Some(value));
    }

    /// Appends an explicit discontinuity/gap marker (`None`), evicting the oldest entry if full.
    pub fn push_gap(&mut self) {
        self.push_entry(None);
    }

    fn push_entry(&mut self, entry: Option<T>) {
        if self.samples.len() == self.capacity {
            self.samples.pop_front();
        }
        self.samples.push_back(entry);
    }

    #[must_use]
    pub fn len(&self) -> usize {
        self.samples.len()
    }

    #[must_use]
    pub const fn capacity(&self) -> usize {
        self.capacity
    }

    #[must_use]
    pub fn is_empty(&self) -> bool {
        self.samples.is_empty()
    }

    /// Returns the most recent entry (which may be `Some(&None)` if the last entry was a gap).
    #[must_use]
    pub fn latest(&self) -> Option<&Option<T>> {
        self.samples.back()
    }

    /// Returns the most recent non-gap value, scanning backwards from newest to oldest.
    #[must_use]
    pub fn latest_value(&self) -> Option<&T> {
        self.samples.iter().rev().find_map(Option::as_ref)
    }

    pub fn iter(&self) -> std::collections::vec_deque::Iter<'_, Option<T>> {
        self.samples.iter()
    }

    #[must_use]
    pub fn as_vec(&self) -> Vec<Option<T>>
    where
        T: Clone,
    {
        self.samples.iter().cloned().collect()
    }

    pub fn clear(&mut self) {
        self.samples.clear();
    }
}

impl<T> Default for HistoryRing<T> {
    fn default() -> Self {
        Self::with_default_capacity()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn default_capacity_is_61() {
        let ring: HistoryRing<f64> = HistoryRing::default();
        assert_eq!(ring.capacity(), 61);
        assert!(ring.is_empty());
    }

    #[test]
    fn zero_capacity_clamps_to_one() {
        let mut ring = HistoryRing::new(0);
        assert_eq!(ring.capacity(), 1);
        ring.push(10);
        ring.push(20);
        assert_eq!(ring.as_vec(), vec![Some(20)]);
    }

    #[test]
    fn evicts_oldest_and_preserves_gaps() {
        let mut ring = HistoryRing::new(4);
        ring.push(1);
        ring.push(2);
        ring.push_gap();
        ring.push(3);
        assert_eq!(ring.as_vec(), vec![Some(1), Some(2), None, Some(3)]);
        assert_eq!(ring.latest(), Some(&Some(3)));

        ring.push(4);
        assert_eq!(ring.as_vec(), vec![Some(2), None, Some(3), Some(4)]);

        ring.push_gap();
        assert_eq!(ring.as_vec(), vec![None, Some(3), Some(4), None]);
        assert_eq!(ring.latest(), Some(&None));
        assert_eq!(ring.latest_value(), Some(&4));
    }

    #[test]
    fn bounded_at_61_samples() {
        let mut ring = HistoryRing::with_default_capacity();
        for i in 0..100_u32 {
            ring.push(i);
        }
        assert_eq!(ring.len(), 61);
        assert_eq!(ring.iter().next(), Some(&Some(39)));
        assert_eq!(ring.latest(), Some(&Some(99)));
    }
}
