using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace Maxine.DataChannel;

/// <summary>
/// Tracks whether the current thread is executing inside a native
/// libdatachannel callback dispatched by this wrapper. Disposal initiated
/// from inside a callback must be deferred: native delete calls block
/// until scheduled callbacks return, so deleting the object whose
/// callback is on the stack would deadlock (or, for child objects, stall
/// the callback thread pool). The wrapper checks this counter in Dispose
/// and queues native deletion to a background thread instead. The
/// counter is thread-static because native callbacks are not continuations:
/// an async handler that yields has already returned to the trampoline,
/// and its later continuations run outside any native callback.
/// </summary>
internal static class CallbackContext
{
    [ThreadStatic]
    private static int depth;

    internal static bool IsInCallback => depth > 0;

    internal static void Enter()
    {
        depth++;
    }

    internal static void Exit()
    {
        depth--;
    }
}

/// <summary>
/// Counts live native peer connections and data channels so that
/// DataChannelRuntime.Cleanup can refuse to unload the native library
/// while objects (and therefore callbacks) still exist.
/// </summary>
internal static class NativeLifetime
{
    private static int liveCount;

    internal static int LiveCount => Volatile.Read(ref liveCount);

    internal static void Register()
    {
        Interlocked.Increment(ref liveCount);
    }

    internal static void Unregister()
    {
        Interlocked.Decrement(ref liveCount);
    }
}

/// <summary>
/// Raises events from native callback threads without ever letting a
/// subscriber exception escape into native code. An exception crossing
/// the ABI boundary into libdatachannel would terminate the process, so
/// every subscriber is invoked in isolation and failures are routed to
/// the owner's callback-exception reporting instead. This also means one
/// throwing handler does not prevent later handlers from running.
/// </summary>
internal static class EventDispatch
{
    internal static void Raise<TArgs>(EventHandler<TArgs>? handler, object sender, TArgs args, Action<Exception> onError)
        where TArgs : EventArgs
    {
        if (handler is null)
            return;
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<TArgs>)subscriber)(sender, args);
            }
            catch (Exception ex)
            {
                onError(ex);
            }
        }
    }

    internal static void Raise(EventHandler? handler, object sender, Action<Exception> onError)
    {
        if (handler is null)
            return;
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler)subscriber)(sender, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                onError(ex);
            }
        }
    }
    internal static void SafeRaiseCallbackException(EventHandler<CallbackExceptionEventArgs>? handler, object sender, Exception exception)
    {
        if (handler is null)
            return;
        var args = new CallbackExceptionEventArgs(exception);
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<CallbackExceptionEventArgs>)subscriber)(sender, args);
            }
            catch
            {
                // Reporting must never recurse or throw into native code.
            }
        }
    }
}

/// <summary>
/// Conversions between managed strings/bytes and native UTF-8 buffers.
/// Native strings returned by libdatachannel string getters include a
/// terminating null in the reported length and fail with
/// RTC_ERR_TOO_SMALL (without truncation) when the buffer is too small;
/// Get implements the grow-on-TooSmall loop around that contract. All
/// buffers are freed or returned to the pool before returning.
/// </summary>
internal static unsafe class NativeString
{
    internal static IntPtr AllocUtf8(string? value)
    {
        if (value is null)
            return IntPtr.Zero;
        int byteCount = Encoding.UTF8.GetByteCount(value);
        IntPtr ptr = Marshal.AllocHGlobal(byteCount + 1);
        try
        {
            Span<byte> destination = new Span<byte>((void*)ptr, byteCount + 1);
            int written = Encoding.UTF8.GetBytes(value, destination);
            destination[written] = 0;
            return ptr;
        }
        catch
        {
            Marshal.FreeHGlobal(ptr);
            throw;
        }
    }

    internal static void Free(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
            Marshal.FreeHGlobal(ptr);
    }
    internal static string Get(Func<IntPtr, int, int> getter, string operation, int initialCapacity = 256)
    {
        int capacity = Math.Max(64, initialCapacity);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(capacity);
            try
            {
                int result;
                fixed (byte* pinned = rented)
                {
                    result = getter((IntPtr)pinned, rented.Length);
                }
                if (result == NativeError.TooSmall)
                {
                    capacity = rented.Length * 2;
                    continue;
                }
                if (result < 0)
                    throw new DataChannelException(operation, result);
                if (result == 0)
                    return string.Empty;
                int length = result - 1;
                if (length < 0)
                    length = 0;
                if (length > rented.Length)
                    length = rented.Length;
                return Encoding.UTF8.GetString(rented, 0, length);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        throw new DataChannelException(operation, NativeError.TooSmall);
    }

    internal static string? GetOrNull(Func<IntPtr, int, int> getter, string operation)
    {
        try
        {
            return Get(getter, operation);
        }
        catch (DataChannelException ex) when (ex.NativeErrorCode == NativeError.NotAvail)
        {
            return null;
        }
    }
    internal static byte[] CopyBytes(sbyte* ptr, int length)
    {
        if (ptr is null || length <= 0)
            return Array.Empty<byte>();
        byte[] copy = new byte[length];
        new ReadOnlySpan<byte>((byte*)ptr, length).CopyTo(copy);
        return copy;
    }

    internal static string PtrToUtf8(sbyte* ptr, int length)
    {
        if (ptr is null || length <= 0)
            return string.Empty;
        return Marshal.PtrToStringUTF8((IntPtr)ptr, length) ?? string.Empty;
    }

    internal static string PtrToUtf8(sbyte* ptr)
    {
        if (ptr is null)
            return string.Empty;
        return Marshal.PtrToStringUTF8((IntPtr)ptr) ?? string.Empty;
    }
}
