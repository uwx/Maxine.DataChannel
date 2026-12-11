using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;

namespace Maxine.DataChannel;

/// <summary>
/// One received message. Text messages are delivered with IsText true
/// and their UTF-8 bytes in Data; reading Text decodes them. Binary
/// messages carry raw bytes. The payload is a private copy made inside
/// the native callback (native buffers are only valid during the
/// callback), so the message stays valid after the callback returns,
/// at the cost of one allocation per message.
/// </summary>
public readonly struct DataChannelMessage
{
    internal DataChannelMessage(byte[] data, bool isText)
    {
        Data = data;
        IsText = isText;
    }

    /// <summary>Message payload bytes (UTF-8 bytes for text messages).</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>True when the remote peer sent this as a text (string) message.</summary>
    public bool IsText { get; }

    /// <summary>True when the payload is empty.</summary>
    public bool IsEmpty => Data.IsEmpty;

    /// <summary>
    /// Decoded text. Throws InvalidOperationException for binary
    /// messages; check IsText first. Decoding allocates a string.
    /// </summary>
    public string Text => IsText
        ? Encoding.UTF8.GetString(Data.Span)
        : throw new InvalidOperationException("This is a binary message. Read Data instead of Text.");
}

/// <summary>Event arguments for a received message.</summary>
public sealed class DataChannelMessageEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public DataChannelMessageEventArgs(DataChannelMessage message)
    {
        Message = message;
    }

    /// <summary>The received message.</summary>
    public DataChannelMessage Message { get; }
}

/// <summary>Event arguments for a channel error reported by the native layer.</summary>
public sealed class DataChannelErrorEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public DataChannelErrorEventArgs(string errorMessage)
    {
        ErrorMessage = errorMessage;
    }

    /// <summary>Native error text.</summary>
    public string ErrorMessage { get; }
}

/// <summary>
/// A WebRTC data channel. Sending is fire-and-forget at the native
/// layer (the library buffers internally), so this wrapper provides
/// backpressure itself: SendAsync waits until the native buffered
/// amount has drained to BufferedAmountLowThreshold before handing
/// over more data, instead of growing native buffers without bound.
/// Receiving is event-based (native message callback); the pull-based
/// native receive API is mutually exclusive with it and is not used.
/// Events run on native callback threads and are serialized per
/// channel. Dispose called from inside a callback on this channel is
/// deferred to a background thread, like PeerConnection disposal.
/// </summary>
public sealed class DataChannel : IDisposable
{

    private enum PendingKind
    {
        Opened,
        Closed,
        Error,
        Message,
        BufferedAmountLow,
    }

    private sealed class PendingEvent
    {
        internal PendingEvent(PendingKind kind, DataChannelMessage message, string? error)
        {
            Kind = kind;
            Message = message;
            Error = error;
        }

        internal PendingKind Kind { get; }

        internal DataChannelMessage Message { get; }

        internal string? Error { get; }

        internal static PendingEvent ForOpened() => new PendingEvent(PendingKind.Opened, default, null);

        internal static PendingEvent ForClosed() => new PendingEvent(PendingKind.Closed, default, null);

        internal static PendingEvent ForError(string error) => new PendingEvent(PendingKind.Error, default, error);

        internal static PendingEvent ForMessage(DataChannelMessage message) => new PendingEvent(PendingKind.Message, message, null);

        internal static PendingEvent ForBufferedAmountLow() => new PendingEvent(PendingKind.BufferedAmountLow, default, null);
    }

    private readonly PeerConnection peerConnection;
    private readonly int id;
    private readonly object gate = new object();
    private readonly object raiseLock = new object();
    private readonly object disposeGate = new object();
    private readonly SemaphoreSlim sendGate = new SemaphoreSlim(1, 1);
    private readonly List<TaskCompletionSource<object?>> drainWaiters = new List<TaskCompletionSource<object?>>();

    private List<PendingEvent> pendingEvents = new List<PendingEvent>();
    private bool activated;
    private GCHandle handle;
    private bool handleAllocated;
    private bool lifetimeRegistered;
    private int disposed;
    private int closeRequested;
    private int bufferedAmountLowThreshold;
    private int maxMessageSizeCache = -1;
    private Task? deferredDelete;
    private Exception? lastCallbackException;

    /// <summary>Raised when the channel opens. Runs on a native thread (or synchronously during activation replay).</summary>
    public event EventHandler? Opened;

    /// <summary>Raised when the channel closes, including when closed as part of disposal. Runs on a native thread.</summary>
    public event EventHandler? Closed;

    /// <summary>Raised when the native layer reports a channel error. Runs on a native thread.</summary>
    public event EventHandler<DataChannelErrorEventArgs>? Error;

    /// <summary>Raised for each received message. Runs on a native thread; keep handlers short and never block them.</summary>
    public event EventHandler<DataChannelMessageEventArgs>? MessageReceived;

    /// <summary>
    /// Raised when the buffered amount falls to at or below
    /// BufferedAmountLowThreshold after having been above it. This is
    /// also the signal SendAsync waits on. Runs on a native thread.
    /// </summary>
    public event EventHandler? BufferedAmountLow;

    /// <summary>
    /// Raised when an event handler on this channel throws. The
    /// exception is also stored in LastCallbackException.
    /// </summary>
    public event EventHandler<CallbackExceptionEventArgs>? CallbackException;

    // Internal: PeerConnection creates channels (local and incoming) and
    // owns the activation step. The native user pointer inherited from
    // the peer connection at channel creation is replaced with this
    // channel's own handle BEFORE any channel callback is registered,
    // so no callback can observe the peer connection's handle in place
    // of this channel's.
    internal unsafe DataChannel(PeerConnection peerConnection, int id, string label, string protocol, DataChannelReliability reliability, int bufferedAmountLowThreshold)
    {
        this.peerConnection = peerConnection;
        this.id = id;
        Label = label;
        Protocol = protocol;
        Reliability = reliability;
        this.bufferedAmountLowThreshold = bufferedAmountLowThreshold;
        try
        {
            handle = GCHandle.Alloc(this);
            handleAllocated = true;
            NativeMethods.rtcSetUserPointer(id, (void*)GCHandle.ToIntPtr(handle));
            NativeError.Check(NativeMethods.rtcSetOpenCallback(id, &OnOpened), "rtcSetOpenCallback");
            NativeError.Check(NativeMethods.rtcSetClosedCallback(id, &OnClosed), "rtcSetClosedCallback");
            NativeError.Check(NativeMethods.rtcSetErrorCallback(id, &OnError), "rtcSetErrorCallback");
            NativeError.Check(NativeMethods.rtcSetMessageCallback(id, &OnMessage), "rtcSetMessageCallback");
            NativeError.Check(NativeMethods.rtcSetBufferedAmountLowCallback(id, &OnBufferedAmountLow), "rtcSetBufferedAmountLowCallback");
            NativeError.Check(NativeMethods.rtcSetBufferedAmountLowThreshold(id, bufferedAmountLowThreshold), "rtcSetBufferedAmountLowThreshold");
            NativeLifetime.Register();
            lifetimeRegistered = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Finalizer safety net; prefer explicit Dispose.</summary>
    ~DataChannel()
    {
        Dispose(false);
    }

    /// <summary>Native identifier (shared id space with generated bindings; see PeerConnection.Id).</summary>
    public int Id => id;

    /// <summary>Owning peer connection.</summary>
    public PeerConnection PeerConnection => peerConnection;

    /// <summary>Channel label captured at creation. Empty when the native label could not be read for an incoming channel.</summary>
    public string Label { get; }

    /// <summary>Channel subprotocol captured at creation (empty string when none).</summary>
    public string Protocol { get; }

    /// <summary>Reliability captured at creation (local) or queried from native (incoming).</summary>
    public DataChannelReliability Reliability { get; }

    /// <summary>True after Dispose has begun.</summary>
    public bool IsDisposed => Volatile.Read(ref disposed) != 0;

    /// <summary>
    /// Live open state from the native layer. Returns false after
    /// Dispose instead of throwing, so poll loops terminate cleanly.
    /// </summary>
    public bool IsOpen => Volatile.Read(ref disposed) == 0 && NativeMethods.rtcIsOpen(id) != 0;

    /// <summary>Live closed state from the native layer; true after Dispose.</summary>
    public bool IsClosed => Volatile.Read(ref disposed) != 0 || NativeMethods.rtcIsClosed(id) != 0;

    /// <summary>SCTP stream id, or -1 when not yet assigned (or after Dispose).</summary>
    public int StreamId
    {
        get
        {
            if (Volatile.Read(ref disposed) != 0)
                return -1;
            int code = NativeMethods.rtcGetDataChannelStream(id);
            return code < 0 ? -1 : code;
        }
    }

    /// <summary>
    /// Maximum message size in bytes (Int32.MaxValue when the native
    /// layer reports no limit). Queries native state; throws
    /// ObjectDisposedException after Dispose.
    /// </summary>
    public int MaxMessageSize
    {
        get
        {
            ThrowIfDisposed();
            return GetNativeMaxMessageSize();
        }
    }

    /// <summary>Bytes currently buffered by the native layer for sending; 0 after Dispose.</summary>
    public int BufferedAmount
    {
        get
        {
            if (Volatile.Read(ref disposed) != 0)
                return 0;
            int code = NativeMethods.rtcGetBufferedAmount(id);
            return code < 0 ? 0 : code;
        }
    }

    /// <summary>
    /// Buffered-amount-low threshold in bytes. SendAsync waits for the
    /// native buffered amount to drain to at or below this value before
    /// sending more. Raising the threshold wakes current SendAsync
    /// waiters to re-check. Setter throws after Dispose; getter returns
    /// the last set value.
    /// </summary>
    public int BufferedAmountLowThreshold
    {
        get => Volatile.Read(ref bufferedAmountLowThreshold);
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), "Buffered amount low threshold must not be negative.");
            ThrowIfDisposed();
            NativeError.Check(NativeMethods.rtcSetBufferedAmountLowThreshold(id, value), "rtcSetBufferedAmountLowThreshold");
            Volatile.Write(ref bufferedAmountLowThreshold, value);
            WakeDrainWaiters(null);
        }
    }

    /// <summary>Most recent exception thrown by an event handler on a native callback thread, if any.</summary>
    public Exception? LastCallbackException => Volatile.Read(ref lastCallbackException);

    /// <summary>
    /// Tries to send a binary message without ever blocking. Returns
    /// false when disposed, not open, larger than MaxMessageSize, or
    /// when the native call fails. Never applies backpressure waiting:
    /// the native layer buffers the message, which is exactly what
    /// SendAsync exists to bound. Safe (non-blocking) from inside
    /// message handlers, for example echo replies. Note a race the
    /// native API cannot report: if the channel closes between the
    /// open check and the native send, the message may be silently
    /// dropped by the library (its send call reports success either
    /// way); observe Closed for liveness.
    /// </summary>
    public bool TrySend(ReadOnlySpan<byte> data)
    {
        if (Volatile.Read(ref disposed) != 0)
            return false;
        if (!IsOpen)
            return false;
        if (data.Length > EffectiveMaxMessageSize())
            return false;
        int code = SendBinaryNative(data);
        return code == NativeError.Success;
    }

    /// <summary>
    /// Sends a binary message, throwing InvalidOperationException when
    /// not open, ArgumentOutOfRangeException when over MaxMessageSize,
    /// ObjectDisposedException after Dispose, and DataChannelException
    /// on native failure. Never blocks waiting for drain; see TrySend
    /// remarks and SendAsync for backpressure.
    /// </summary>
    public void Send(ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        if (!IsOpen)
            throw new InvalidOperationException("The data channel is not open.");
        if (data.Length > EffectiveMaxMessageSize())
            throw new ArgumentOutOfRangeException(nameof(data), "Message size exceeds the channel maximum message size.");
        int code = SendBinaryNative(data);
        NativeError.Check(code, "rtcSendMessage");
    }

    /// <summary>TrySend for text: sends a UTF-8 string message (native string path, so the remote peer observes a text message, not binary). See TrySend(ReadOnlySpan) remarks.</summary>
    public bool TrySend(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Volatile.Read(ref disposed) != 0)
            return false;
        if (!IsOpen)
            return false;
        if (Encoding.UTF8.GetByteCount(text) > EffectiveMaxMessageSize())
            return false;
        int code = SendTextNative(text);
        return code == NativeError.Success;
    }

    /// <summary>Send for text. See Send(ReadOnlySpan) remarks.</summary>
    public void Send(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ThrowIfDisposed();
        if (!IsOpen)
            throw new InvalidOperationException("The data channel is not open.");
        if (Encoding.UTF8.GetByteCount(text) > EffectiveMaxMessageSize())
            throw new ArgumentOutOfRangeException(nameof(text), "Message size exceeds the channel maximum message size.");
        int code = SendTextNative(text);
        NativeError.Check(code, "rtcSendMessage");
    }

    /// <summary>
    /// Sends a binary message with backpressure: waits until the
    /// native buffered amount is at or below BufferedAmountLowThreshold
    /// (signaled by the native buffered-amount-low callback, never by
    /// polling), then hands the message to the native layer. Concurrent
    /// calls are serialized so messages are handed over in semaphore
    /// acquisition order; mixing in synchronous Send calls from other
    /// threads forfeits ordering relative to in-flight SendAsync calls.
    /// Cancellation abandons the wait without sending. A faulted or
    /// closed channel faults the wait instead of hanging. Payload
    /// validation matches Send.
    /// </summary>
    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        return SendCoreAsync(data, null, data.Length, cancellationToken);
    }

    /// <summary>SendAsync for text. See SendAsync(ReadOnlyMemory, CancellationToken) remarks.</summary>
    public Task SendTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SendCoreAsync(default, text, Encoding.UTF8.GetByteCount(text), cancellationToken);
    }

    private async Task SendCoreAsync(ReadOnlyMemory<byte> data, string? text, int payloadByteCount, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOpen)
            throw new InvalidOperationException("The data channel is not open.");
        if (payloadByteCount > EffectiveMaxMessageSize())
            throw new ArgumentOutOfRangeException(nameof(data), "Message size exceeds the channel maximum message size.");

        await sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                ThrowIfDisposed();
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsOpen)
                    throw new InvalidOperationException("The data channel closed while waiting to send.");
                if (BufferedAmount <= Volatile.Read(ref bufferedAmountLowThreshold))
                    break;
                await WaitForDrainAsync(cancellationToken).ConfigureAwait(false);
            }

            ThrowIfDisposed();
            int code = text is null ? SendBinaryNative(data) : SendTextNative(text);
            NativeError.Check(code, "rtcSendMessage");
        }
        finally
        {
            sendGate.Release();
        }
    }

    private async Task WaitForDrainAsync(CancellationToken cancellationToken)
    {
        var waiter = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            drainWaiters.Add(waiter);
        }
        if (Volatile.Read(ref disposed) != 0 || IsClosed || BufferedAmount <= Volatile.Read(ref bufferedAmountLowThreshold))
        {
            lock (gate)
            {
                drainWaiters.Remove(waiter);
            }
            return;
        }
        CancellationTokenRegistration registration = default;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(() => waiter.TrySetCanceled(cancellationToken));
        try
        {
            await waiter.Task.ConfigureAwait(false);
        }
        finally
        {
            registration.Dispose();
            lock (gate)
            {
                drainWaiters.Remove(waiter);
            }
        }
    }

    private unsafe int SendBinaryNative(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            fixed (byte* empty = Array.Empty<byte>())
            {
                return NativeMethods.rtcSendMessage(id, (sbyte*)empty, 0);
            }
        }
        fixed (byte* ptr = data)
        {
            return NativeMethods.rtcSendMessage(id, (sbyte*)ptr, data.Length);
        }
    }

    private unsafe int SendBinaryNative(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
        {
            fixed (byte* empty = Array.Empty<byte>())
            {
                return NativeMethods.rtcSendMessage(id, (sbyte*)empty, 0);
            }
        }
        fixed (byte* ptr = data.Span)
        {
            return NativeMethods.rtcSendMessage(id, (sbyte*)ptr, data.Length);
        }
    }

    private unsafe int SendTextNative(string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount + 1);
        try
        {
            int written = Encoding.UTF8.GetBytes(text, rented);
            rented[written] = 0;
            fixed (byte* ptr = rented)
            {
                return NativeMethods.rtcSendMessage(id, (sbyte*)ptr, -1);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private int GetNativeMaxMessageSize()
    {
        int code = NativeMethods.rtcMaxMessageSize(id);
        return code < 0 ? int.MaxValue : code;
    }

    private int EffectiveMaxMessageSize()
    {
        int cached = Volatile.Read(ref maxMessageSizeCache);
        if (cached >= 0)
            return cached;
        int fresh = GetNativeMaxMessageSize();
        Volatile.Write(ref maxMessageSizeCache, fresh);
        return fresh;
    }

    private void WakeDrainWaiters(Exception? error)
    {
        TaskCompletionSource<object?>[] snapshot;
        lock (gate)
        {
            if (drainWaiters.Count == 0)
                return;
            snapshot = drainWaiters.ToArray();
            drainWaiters.Clear();
        }
        foreach (TaskCompletionSource<object?> waiter in snapshot)
        {
            if (error is null)
                waiter.TrySetResult(null);
            else
                waiter.TrySetException(error);
        }
    }

    /// <summary>
    /// Closes the channel without deleting it (the Closed event fires;
    /// it may fire synchronously before this call returns). Idempotent.
    /// After Close the channel stays unusable but the wrapper object can
    /// still be disposed. Buffered unsent data may be discarded by the
    /// native layer on close.
    /// </summary>
    public void Close()
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        if (Interlocked.Exchange(ref closeRequested, 1) != 0)
            return;
        int code = NativeMethods.rtcClose(id);
        NativeError.Check(code, "rtcClose");
    }

    /// <summary>
    /// Closes and deletes the native channel and releases the callback
    /// handle. Idempotent and non-throwing. From inside a callback on
    /// this channel, native deletion is deferred to a background thread
    /// because native deletes block until callbacks return. The Closed
    /// event may be raised synchronously as part of deletion when the
    /// channel was not already closed.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        WakeDrainWaiters(new ObjectDisposedException(nameof(DataChannel)));
        if (disposing)
            peerConnection.UnregisterChannel(this);
        if (CallbackContext.IsInCallback)
        {
            lock (disposeGate)
            {
                deferredDelete = Task.Run(() => DeleteNative());
            }
            return;
        }
        DeleteNative();
    }

    /// <summary>Disposes and completes when any deferred native deletion has finished. Never await from inside a callback handler (see PeerConnection.DisposeAsync).</summary>
    public ValueTask DisposeAsync()
    {
        Task? deferred;
        lock (disposeGate)
        {
            deferred = deferredDelete;
        }
        if (deferred is not null)
            return new ValueTask(deferred);
        Dispose();
        lock (disposeGate)
        {
            deferred = deferredDelete;
        }
        return deferred is null ? default : new ValueTask(deferred);
    }

    private void DeleteNative()
    {
        try
        {
            NativeMethods.rtcDeleteDataChannel(id);
        }
        catch
        {
        }
        FreeHandle();
        if (lifetimeRegistered)
        {
            lifetimeRegistered = false;
            NativeLifetime.Unregister();
        }
    }

    private void FreeHandle()
    {
        if (handleAllocated)
        {
            handleAllocated = false;
            handle.Free();
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref disposed) != 0)
            throw new ObjectDisposedException(nameof(DataChannel));
    }

    internal void ReportCallbackException(Exception exception)
    {
        Volatile.Write(ref lastCallbackException, exception);
        EventDispatch.SafeRaiseCallbackException(CallbackException, this, exception);
    }

    private static unsafe DataChannel? Resolve(void* ptr)
    {
        if (ptr is null)
            return null;
        object? target = GCHandle.FromIntPtr((IntPtr)ptr).Target;
        return target as DataChannel;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnOpened(int id, void* ptr)
    {
        CallbackContext.Enter();
        DataChannel? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleOpened();
        }
        catch (Exception ex)
        {
            self?.ReportCallbackException(ex);
        }
        finally
        {
            CallbackContext.Exit();
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnClosed(int id, void* ptr)
    {
        CallbackContext.Enter();
        DataChannel? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleClosed();
        }
        catch (Exception ex)
        {
            self?.ReportCallbackException(ex);
        }
        finally
        {
            CallbackContext.Exit();
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnError(int id, sbyte* error, void* ptr)
    {
        CallbackContext.Enter();
        DataChannel? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleError(NativeString.PtrToUtf8(error));
        }
        catch (Exception ex)
        {
            self?.ReportCallbackException(ex);
        }
        finally
        {
            CallbackContext.Exit();
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnMessage(int id, sbyte* message, int size, void* ptr)
    {
        CallbackContext.Enter();
        DataChannel? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is null)
                return;
            DataChannelMessage received;
            if (size >= 0)
            {
                received = new DataChannelMessage(NativeString.CopyBytes(message, size), false);
            }
            else
            {
                int textLength = -size - 1;
                if (textLength < 0)
                    textLength = 0;
                received = new DataChannelMessage(NativeString.CopyBytes(message, textLength), true);
            }
            self.DispatchMessage(received);
        }
        catch (Exception ex)
        {
            self?.ReportCallbackException(ex);
        }
        finally
        {
            CallbackContext.Exit();
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnBufferedAmountLow(int id, void* ptr)
    {
        CallbackContext.Enter();
        DataChannel? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleBufferedAmountLow();
        }
        catch (Exception ex)
        {
            self?.ReportCallbackException(ex);
        }
        finally
        {
            CallbackContext.Exit();
        }
    }

    private void HandleOpened()
    {
        try
        {
            Volatile.Write(ref maxMessageSizeCache, GetNativeMaxMessageSize());
        }
        catch
        {
        }
        if (TryQueuePending(PendingEvent.ForOpened()))
            return;
        lock (raiseLock)
        {
            RaiseOpened();
        }
    }

    private void HandleClosed()
    {
        WakeDrainWaiters(new InvalidOperationException("The data channel closed while waiting to send."));
        if (TryQueuePending(PendingEvent.ForClosed()))
            return;
        lock (raiseLock)
        {
            RaiseClosed();
        }
    }

    private void HandleError(string error)
    {
        if (TryQueuePending(PendingEvent.ForError(error)))
            return;
        lock (raiseLock)
        {
            RaiseError(error);
        }
    }

    private void HandleBufferedAmountLow()
    {
        if (TryQueuePending(PendingEvent.ForBufferedAmountLow()))
            return;
        WakeDrainWaiters(null);
        lock (raiseLock)
        {
            RaiseBufferedAmountLow();
        }
    }

    private void DispatchMessage(DataChannelMessage message)
    {
        if (TryQueuePending(PendingEvent.ForMessage(message)))
            return;
        lock (raiseLock)
        {
            RaiseMessage(message);
        }
    }

    private bool TryQueuePending(PendingEvent pending)
    {
        lock (gate)
        {
            if (!activated)
            {
                pendingEvents.Add(pending);
                return true;
            }
            return false;
        }
    }

    private void RaiseOpened()
    {
        EventDispatch.Raise(Opened, this, ReportCallbackException);
    }

    private void RaiseClosed()
    {
        EventDispatch.Raise(Closed, this, ReportCallbackException);
    }

    private void RaiseError(string error)
    {
        EventDispatch.Raise(Error, this, new DataChannelErrorEventArgs(error), ReportCallbackException);
    }

    private void RaiseMessage(DataChannelMessage message)
    {
        EventDispatch.Raise(MessageReceived, this, new DataChannelMessageEventArgs(message), ReportCallbackException);
    }

    private void RaiseBufferedAmountLow()
    {
        EventDispatch.Raise(BufferedAmountLow, this, ReportCallbackException);
    }

    // Activates event delivery. PeerConnection calls this for locally
    // created channels before returning them, and for incoming channels
    // after DataChannelReceived handlers return, so handlers subscribed
    // synchronously inside DataChannelReceived observe the buffered
    // prefix (open and any early messages) in order. Idempotent.
    internal void Activate()
    {
        List<PendingEvent> replay;
        lock (gate)
        {
            if (activated)
                return;
            activated = true;
            replay = pendingEvents;
            pendingEvents = new List<PendingEvent>();
        }
        if (replay.Count == 0)
            return;
        lock (raiseLock)
        {
            foreach (PendingEvent pending in replay)
                Replay(pending);
        }
    }

    private void Replay(PendingEvent pending)
    {
        switch (pending.Kind)
        {
            case PendingKind.Opened:
                RaiseOpened();
                break;
            case PendingKind.Closed:
                RaiseClosed();
                break;
            case PendingKind.Error:
                RaiseError(pending.Error ?? string.Empty);
                break;
            case PendingKind.Message:
                RaiseMessage(pending.Message);
                break;
            case PendingKind.BufferedAmountLow:
                WakeDrainWaiters(null);
                RaiseBufferedAmountLow();
                break;
        }
    }
}
