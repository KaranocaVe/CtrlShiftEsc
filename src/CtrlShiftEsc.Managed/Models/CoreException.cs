namespace CtrlShiftEsc.Managed.Models;

/// <summary>
/// Structured exception surfaced when a native <c>ctrlshiftesc_core</c> call fails.
/// Carries the exact <see cref="CoreStatusCode"/> and the UTF-8 diagnostic from <c>cse_last_error</c>.
/// </summary>
public sealed class CoreException : Exception
{
    public CoreException(CoreStatusCode statusCode, string operation, string? nativeError = null)
        : base(BuildMessage(statusCode, operation, nativeError))
    {
        StatusCode = statusCode;
        Operation = operation;
        NativeError = nativeError;
    }

    public CoreStatusCode StatusCode { get; }

    public string Operation { get; }

    public string? NativeError { get; }

    private static string BuildMessage(CoreStatusCode statusCode, string operation, string? nativeError) =>
        string.IsNullOrWhiteSpace(nativeError)
            ? $"Native core operation '{operation}' failed with status {statusCode}."
            : $"Native core operation '{operation}' failed with status {statusCode}: {nativeError}";
}
