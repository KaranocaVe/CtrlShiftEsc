namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Zero-allocation, bounded, thread-safe float ring buffer for real-time telemetry charts.
/// Supports <see cref="float.NaN"/> as explicit pause/sleep gap markers.
/// </summary>
public sealed class RingSeries
{
    public const int DefaultCapacity = 61;

    private readonly Lock _sync = new();
    private readonly float[] _buffer;
    private int _head;
    private int _count;
    private ulong _tickIndex;
    private ulong _contentVersion;
    private int _sameRunLength;
    private float _latest = float.NaN;
    private float _latestFinite = float.NaN;
    private float _cachedMax;
    private bool _hasFiniteCachedMax;
    private bool _maxDirty;

    public RingSeries(int capacity = DefaultCapacity, string? label = null)
    {
        if (capacity < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "RingSeries capacity must be at least 2.");
        }

        _buffer = new float[capacity];
        Array.Fill(_buffer, float.NaN);
        Label = label;
    }

    /// <summary>
    /// Optional human-readable series label (e.g., <c>CPU 0</c>, <c>P0</c>, <c>E4</c>).
    /// </summary>
    public string? Label { get; set; }

    /// <summary>
    /// Fixed sample capacity (default 61, covering 60 intervals).
    /// </summary>
    public int Capacity => _buffer.Length;

    /// <summary>
    /// Number of samples currently populated (0 to <see cref="Capacity"/>).
    /// </summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _count;
            }
        }
    }

    /// <summary>
    /// Monotonically increasing write counter driving scrolling vertical grid phase.
    /// </summary>
    public ulong TickIndex
    {
        get
        {
            lock (_sync)
            {
                return _tickIndex;
            }
        }
    }

    /// <summary>
    /// Monotonic version that increments only when the visible sample sequence changes
    /// (stays constant when pushing identical samples onto an already-full uniform ring,
    /// such as an idle 0% sparkline).
    /// </summary>
    public ulong ContentVersion
    {
        get
        {
            lock (_sync)
            {
                return _contentVersion;
            }
        }
    }

    /// <summary>
    /// Most recently pushed sample value (may be <see cref="float.NaN"/> if empty or a gap marker).
    /// </summary>
    public float Latest
    {
        get
        {
            lock (_sync)
            {
                return _latest;
            }
        }
    }

    /// <summary>
    /// Most recently pushed finite sample value, or <see cref="float.NaN"/> if none exist.
    /// </summary>
    public float LatestFinite
    {
        get
        {
            lock (_sync)
            {
                return _latestFinite;
            }
        }
    }

    /// <summary>
    /// Pushes a sample into the ring buffer with zero heap allocations.
    /// Pass <see cref="float.NaN"/> to insert a pause or sleep gap marker.
    /// </summary>
    public void Push(float value)
    {
        lock (_sync)
        {
            bool bufferWasFull = _count == _buffer.Length;
            float overwritten = bufferWasFull ? _buffer[_head] : float.NaN;
            bool sameAsLatest = _count > 0 &&
                ((float.IsNaN(value) && float.IsNaN(_latest)) || value == _latest);
            bool wasUniformAndUnchanged = bufferWasFull && _sameRunLength >= _buffer.Length && sameAsLatest;

            _buffer[_head] = value;
            _head++;
            if (_head == _buffer.Length)
            {
                _head = 0;
            }

            if (_count < _buffer.Length)
            {
                _count++;
            }

            _sameRunLength = sameAsLatest
                ? Math.Min(_buffer.Length, _sameRunLength + 1)
                : 1;

            _tickIndex++;
            if (!wasUniformAndUnchanged)
            {
                _contentVersion++;
            }

            _latest = value;
            if (float.IsFinite(value))
            {
                _latestFinite = value;
            }

            if (!_maxDirty)
            {
                if (bufferWasFull && float.IsFinite(overwritten) && _hasFiniteCachedMax && overwritten >= _cachedMax)
                {
                    if (float.IsFinite(value) && value >= _cachedMax)
                    {
                        _cachedMax = value;
                    }
                    else
                    {
                        _maxDirty = true;
                    }
                }
                else if (float.IsFinite(value) && (!_hasFiniteCachedMax || value > _cachedMax))
                {
                    _cachedMax = value;
                    _hasFiniteCachedMax = true;
                }
            }
        }
    }

    /// <summary>
    /// Inserts a <see cref="float.NaN"/> gap marker (e.g., on system sleep or pause).
    /// </summary>
    public void PushGap() => Push(float.NaN);

    /// <summary>
    /// Resets the series to an empty state without reallocating the backing buffer.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            Array.Fill(_buffer, float.NaN);
            _head = 0;
            _count = 0;
            _tickIndex = 0;
            _sameRunLength = 0;
            _contentVersion++;
            _latest = float.NaN;
            _latestFinite = float.NaN;
            _cachedMax = 0f;
            _hasFiniteCachedMax = false;
            _maxDirty = false;
        }
    }

    /// <summary>
    /// Copies samples in chronological order (oldest to newest) into <paramref name="destination"/>.
    /// Returns the number of samples written. Zero heap allocations.
    /// </summary>
    public int CopyTo(Span<float> destination) => CopyTo(destination, out _);

    /// <summary>
    /// Atomically copies chronological samples (oldest to newest) and captures <paramref name="tickIndex"/>.
    /// Zero heap allocations.
    /// </summary>
    public int CopyTo(Span<float> destination, out ulong tickIndex)
    {
        lock (_sync)
        {
            tickIndex = _tickIndex;
            if (_count == 0 || destination.IsEmpty)
            {
                return 0;
            }

            var toCopy = Math.Min(_count, destination.Length);
            var capacity = _buffer.Length;

            // Index of the oldest sample among the `toCopy` most recent samples.
            var start = _head - toCopy;
            if (start < 0)
            {
                start += capacity;
            }

            var firstChunk = Math.Min(toCopy, capacity - start);
            _buffer.AsSpan(start, firstChunk).CopyTo(destination);

            var remaining = toCopy - firstChunk;
            if (remaining > 0)
            {
                _buffer.AsSpan(0, remaining).CopyTo(destination.Slice(firstChunk));
            }

            return toCopy;
        }
    }

    /// <summary>
    /// Returns the maximum finite value currently stored in the ring buffer, or <c>0f</c> if no finite values exist.
    /// </summary>
    public float MaxValue()
    {
        lock (_sync)
        {
            if (!_maxDirty)
            {
                return _hasFiniteCachedMax ? _cachedMax : 0f;
            }

            var found = false;
            var max = 0f;
            var capacity = _buffer.Length;
            var start = _head - _count;
            if (start < 0)
            {
                start += capacity;
            }

            for (var i = 0; i < _count; i++)
            {
                var idx = start + i;
                if (idx >= capacity)
                {
                    idx -= capacity;
                }

                var v = _buffer[idx];
                if (float.IsFinite(v) && (!found || v > max))
                {
                    max = v;
                    found = true;
                }
            }

            _hasFiniteCachedMax = found;
            _cachedMax = found ? max : 0f;
            _maxDirty = false;
            return _cachedMax;
        }
    }

    /// <summary>
    /// Returns the minimum finite value currently stored in the ring buffer, or <c>0f</c> if no finite values exist.
    /// </summary>
    public float MinValue()
    {
        lock (_sync)
        {
            var found = false;
            var min = 0f;
            var capacity = _buffer.Length;
            var start = _head - _count;
            if (start < 0)
            {
                start += capacity;
            }

            for (var i = 0; i < _count; i++)
            {
                var idx = start + i;
                if (idx >= capacity)
                {
                    idx -= capacity;
                }

                var v = _buffer[idx];
                if (float.IsFinite(v) && (!found || v < min))
                {
                    min = v;
                    found = true;
                }
            }

            return found ? min : 0f;
        }
    }
}
