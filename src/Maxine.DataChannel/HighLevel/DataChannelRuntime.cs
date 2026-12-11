using System;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Maxine.DataChannel;

/// <summary>
/// Process-global controls for the native library: logging, preload,
/// thread pool sizing, and cleanup. Call Initialize and Preload before
/// creating any PeerConnection to get deterministic first-connection
/// timing (resources are otherwise lazy-loaded on first use, which makes
/// the first connection measurably slower). Cleanup unloads the native
/// library and destroys any objects still registered in its global maps;
/// this wrapper refuses to call it while wrapper objects are alive or
/// while any thread is inside a native callback, because native cleanup
/// blocks until every callback returns and must never run there.
/// </summary>
public static class DataChannelRuntime
{
    /// <summary>
    /// The libdatachannel version the bundled header and hand-written
    /// imports in this folder target. The native shared library loaded
    /// at runtime should be a matching 0.25.0 build; this constant is a
    /// diagnostic for the pinned interop surface, not a probe of the
    /// loaded library (upstream exports no version query in the C API).
    /// </summary>
    public const string NativeVersion = "0.25.0";

    private static Action<RtcLogLevel, string>? logHandler;

    /// <summary>
    /// Number of wrapper PeerConnection and DataChannel objects whose
    /// native counterparts have not yet been deleted. Diagnostics only.
    /// </summary>
    public static int LiveObjectCount => NativeLifetime.LiveCount;

    /// <summary>
    /// Sets the native log level and optional managed log handler.
    /// Passing a null handler restores native logging to stdout (the
    /// upstream default when the callback is null). May be called again
    /// to replace the handler; the previous handler reference is released
    /// after the new one is installed. Call before creating peer
    /// connections. Handler exceptions are caught and dropped: logging
    /// runs on native threads and must never throw back into the library.
    /// </summary>
    public static void Initialize(RtcLogLevel level = RtcLogLevel.Warning, Action<RtcLogLevel, string>? logHandler = null)
    {
        InitLoggerNative(level, logHandler is not null);
        DataChannelRuntime.logHandler = logHandler;
    }

    private static unsafe void InitLoggerNative(RtcLogLevel level, bool useHandler)
    {
        delegate* unmanaged[Cdecl]<Native.rtcLogLevel, sbyte*, void> callback = null;
        if (useHandler)
            callback = &OnNativeLog;
        NativeMethods.rtcInitLogger((Native.rtcLogLevel)(int)level, callback);
    }
    /// <summary>
    /// Preloads native global resources (thread pool, certificates).
    /// Blocks until done; a no-op when already loaded. Returns false if
    /// preloading failed.
    /// </summary>
    public static bool Preload()
    {
        return NativeMethods.rtcPreload() != 0;
    }

    /// <summary>
    /// Sets the native thread pool size. Applied when threads are
    /// spawned, so call before creating peer connections. Count must
    /// be non-zero.
    /// </summary>
    public static void SetThreadPoolSize(uint count)
    {
        if (count == 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Thread pool size must be non-zero.");
        NativeError.Check(NativeMethods.rtcSetThreadPoolSize(count), "rtcSetThreadPoolSize");
    }

    /// <summary>
    /// Unloads native global resources. Throws InvalidOperationException
    /// when wrapper objects are still alive or when called from inside a
    /// native callback; dispose all peer connections and channels first.
    /// After cleanup the library lazy-loads again on next use.
    /// </summary>
    public static void Cleanup()
    {
        if (CallbackContext.IsInCallback)
            throw new InvalidOperationException("rtcCleanup must never be called from a native callback.");
        if (NativeLifetime.LiveCount > 0)
            throw new InvalidOperationException("Dispose all PeerConnection and DataChannel instances before calling Cleanup.");
        NativeMethods.rtcCleanup();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnNativeLog(Native.rtcLogLevel level, sbyte* message)
    {
        CallbackContext.Enter();
        try
        {
            Action<RtcLogLevel, string>? handler = logHandler;
            if (handler is null)
                return;
            string text = Marshal.PtrToStringUTF8((IntPtr)message) ?? string.Empty;
            handler((RtcLogLevel)(int)level, text);
        }
        catch
        {
            // Logging must never throw into native code.
        }
        finally
        {
            CallbackContext.Exit();
        }
    }
}
