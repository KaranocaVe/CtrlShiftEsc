namespace CtrlShiftEsc.Managed.Models;

/// <summary>
/// A telemetry measurement paired with its explicit <see cref="MetricAvailability"/> status.
/// </summary>
public readonly record struct MetricValue<T>(T Value, MetricAvailability Availability)
{
    public bool IsAvailable => Availability == MetricAvailability.Available;

    public static MetricValue<T> Available(T value) => new(value, MetricAvailability.Available);

    public static MetricValue<T> Unavailable(MetricAvailability availability, T defaultValue = default!)
    {
        if (availability == MetricAvailability.Available)
        {
            throw new ArgumentException("Use MetricValue<T>.Available for available metrics.", nameof(availability));
        }

        return new(defaultValue, availability);
    }

    public T? GetValueOrDefault() => IsAvailable ? Value : default;
}
