using System;

namespace Maxine.DataChannel;

/// <summary>
/// Thrown when a libdatachannel C API call fails. Synchronous wrapper
/// methods surface native failures as this exception instead of silently
/// dropping messages or descriptions; fire-and-forget and polling helpers
/// (TrySend, state properties) report failure without throwing.
/// </summary>
public sealed class DataChannelException : Exception
{
    /// <summary>Initializes a new instance with an operation name and a native RTC_ERR_* code.</summary>
    public DataChannelException(string operation, int nativeErrorCode)
        : base(Describe(operation, nativeErrorCode))
    {
        Operation = operation;
        NativeErrorCode = nativeErrorCode;
    }

    /// <summary>The wrapper operation that failed, for example "rtcSetRemoteDescription".</summary>
    public string Operation { get; }

    /// <summary>
    /// The native error code: 0 success, -1 invalid argument,
    /// -2 runtime failure, -3 element not available, -4 buffer too small.
    /// </summary>
    public int NativeErrorCode { get; }

    private static string Describe(string operation, int nativeErrorCode)
    {
        string name = nativeErrorCode switch
        {
            0 => "RTC_ERR_SUCCESS",
            -1 => "RTC_ERR_INVALID",
            -2 => "RTC_ERR_FAILURE",
            -3 => "RTC_ERR_NOT_AVAIL",
            -4 => "RTC_ERR_TOO_SMALL",
            _ => "RTC_ERR_UNKNOWN",
        };
        return operation + " failed with " + name + " (" + nativeErrorCode + ").";
    }
}

/// <summary>
/// Event arguments for an exception thrown by a user event handler while
/// running on a native callback thread. Such exceptions can never be
/// allowed to cross back into native code (that would terminate the
/// process), so the wrapper catches them and reports them here instead.
/// </summary>
public sealed class CallbackExceptionEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public CallbackExceptionEventArgs(Exception exception)
    {
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));
    }

    /// <summary>The exception thrown by the event handler.</summary>
    public Exception Exception { get; }
}

internal static class NativeError
{
    internal const int Success = 0;
    internal const int Invalid = -1;
    internal const int Failure = -2;
    internal const int NotAvail = -3;
    internal const int TooSmall = -4;

    internal static void Check(int code, string operation)
    {
        if (code != Success)
            throw new DataChannelException(operation, code);
    }

    internal static bool Succeeded(int code) => code == Success;
}
