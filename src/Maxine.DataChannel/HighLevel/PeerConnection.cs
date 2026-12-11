using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Maxine.DataChannel;

/// <summary>Event arguments for a peer connection state change.</summary>
public sealed class PeerConnectionStateChangedEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public PeerConnectionStateChangedEventArgs(PeerConnectionState previous, PeerConnectionState current)
    {
        Previous = previous;
        Current = current;
    }

    /// <summary>Previous state.</summary>
    public PeerConnectionState Previous { get; }

    /// <summary>New state.</summary>
    public PeerConnectionState Current { get; }
}

/// <summary>Event arguments for an ICE state change.</summary>
public sealed class IceStateChangedEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public IceStateChangedEventArgs(IceState previous, IceState current)
    {
        Previous = previous;
        Current = current;
    }

    /// <summary>Previous state.</summary>
    public IceState Previous { get; }

    /// <summary>New state.</summary>
    public IceState Current { get; }
}

/// <summary>Event arguments for an ICE gathering state change.</summary>
public sealed class IceGatheringStateChangedEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public IceGatheringStateChangedEventArgs(IceGatheringState previous, IceGatheringState current)
    {
        Previous = previous;
        Current = current;
    }

    /// <summary>Previous state.</summary>
    public IceGatheringState Previous { get; }

    /// <summary>New state.</summary>
    public IceGatheringState Current { get; }
}

/// <summary>Event arguments for a signaling state change.</summary>
public sealed class SignalingStateChangedEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public SignalingStateChangedEventArgs(SignalingState previous, SignalingState current)
    {
        Previous = previous;
        Current = current;
    }

    /// <summary>Previous state.</summary>
    public SignalingState Previous { get; }

    /// <summary>New state.</summary>
    public SignalingState Current { get; }
}

/// <summary>Event arguments for a locally generated session description.</summary>
public sealed class LocalDescriptionEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public LocalDescriptionEventArgs(SessionDescription description)
    {
        Description = description;
    }

    /// <summary>The local description to send to the remote peer.</summary>
    public SessionDescription Description { get; }
}

/// <summary>Event arguments for a locally gathered ICE candidate.</summary>
public sealed class IceCandidateEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public IceCandidateEventArgs(IceCandidateInfo candidate)
    {
        Candidate = candidate;
    }

    /// <summary>The locally gathered candidate.</summary>
    public IceCandidateInfo Candidate { get; }
}

/// <summary>
/// Event arguments for a data channel created by the remote peer.
/// Subscribe to the channel's own events synchronously inside this
/// handler: events that arrive before the handler returns are buffered
/// by the channel and replayed immediately afterwards, so a handler
/// subscribed there sees the full sequence in order.
/// </summary>
public sealed class DataChannelEventArgs : EventArgs
{
    /// <summary>Initializes a new instance.</summary>
    public DataChannelEventArgs(DataChannel channel)
    {
        Channel = channel;
    }

    /// <summary>The incoming channel.</summary>
    public DataChannel Channel { get; }
}

/// <summary>
/// A WebRTC peer connection with signaling over the application's own
/// transport, optional automatic negotiation, and data channel support.
/// The native object is created in the constructor and destroyed by
/// Dispose (children channels first, then the connection; both native
/// deletes block until in-flight callbacks return, so Dispose called
/// from inside any callback on this connection or its channels is
/// deferred to a background thread rather than blocking the callback).
/// Events are raised on native library threads; keep handlers short,
/// never block them, and never wait synchronously on disposal or
/// signaling tasks from inside a handler.
/// </summary>
public sealed class PeerConnection : IDisposable
{

    private readonly object gate = new object();
    private readonly object disposeGate = new object();
    private readonly HashSet<DataChannel> channels = new HashSet<DataChannel>();
    private readonly List<IceCandidateInfo> localCandidates = new List<IceCandidateInfo>();
    private readonly int id;
    private readonly bool disableAutoNegotiation;
    private readonly int incomingBufferedAmountLowThreshold;

    private GCHandle handle;
    private bool handleAllocated;
    private bool lifetimeRegistered;
    private int disposed;
    private int closeRequested;
    private Task? deferredDelete;

    private int stateValue;
    private int iceStateValue;
    private int gatheringStateValue;
    private int signalingStateValue;
    private SessionDescription? lastLocalDescription;
    private Exception? lastCallbackException;

    private TaskCompletionSource<SessionDescription>? pendingLocalDescription;
    private bool localDescriptionInFlight;

    /// <summary>Raised when the peer connection state changes. Runs on a native thread.</summary>
    public event EventHandler<PeerConnectionStateChangedEventArgs>? StateChanged;

    /// <summary>Raised when the ICE state changes. Runs on a native thread.</summary>
    public event EventHandler<IceStateChangedEventArgs>? IceStateChanged;

    /// <summary>Raised when ICE gathering state changes. Runs on a native thread.</summary>
    public event EventHandler<IceGatheringStateChangedEventArgs>? GatheringStateChanged;

    /// <summary>Raised when the signaling state changes. Runs on a native thread.</summary>
    public event EventHandler<SignalingStateChangedEventArgs>? SignalingStateChanged;

    /// <summary>
    /// Raised for every locally generated description, whether requested
    /// through SetLocalDescriptionAsync or generated automatically by
    /// negotiation. Forward Description.Sdp and Description.Type over the
    /// signaling channel (unless gathering is still in progress and the
    /// application prefers a single complete description; see
    /// GatheringStateChanged). Runs on a native thread.
    /// </summary>
    public event EventHandler<LocalDescriptionEventArgs>? LocalDescriptionReceived;

    /// <summary>
    /// Raised for each locally gathered ICE candidate for trickle
    /// signaling. Candidates are also retained in LocalCandidates for
    /// non-trickle flows. Runs on a native thread.
    /// </summary>
    public event EventHandler<IceCandidateEventArgs>? IceCandidateReceived;

    /// <summary>
    /// Raised when the remote peer creates a data channel. Subscribe to
    /// the channel's events synchronously in the handler. Runs on a
    /// native thread.
    /// </summary>
    public event EventHandler<DataChannelEventArgs>? DataChannelReceived;

    /// <summary>
    /// Raised when an event handler on this connection throws. The
    /// exception is also stored in LastCallbackException. Handler
    /// exceptions are caught here because they must never cross into
    /// native code.
    /// </summary>
    public event EventHandler<CallbackExceptionEventArgs>? CallbackException;

    /// <summary>
    /// Creates a peer connection and registers all native callbacks.
    /// Throws DataChannelException when native creation or callback
    /// registration fails (the half-created native object is deleted
    /// before the exception escapes).
    /// </summary>
    public unsafe PeerConnection(PeerConnectionOptions? options = null)
    {
        options ??= new PeerConnectionOptions();
        OptionsValidation.ValidatePeerConnectionOptions(options);
        disableAutoNegotiation = options.DisableAutoNegotiation;
        incomingBufferedAmountLowThreshold = options.DataChannelBufferedAmountLowThreshold;

        var config = new NativeConfiguration
        {
            certificateType = (int)options.CertificateType,
            iceTransportPolicy = (int)options.IceTransportPolicy,
            enableIceTcp = options.EnableIceTcp ? (byte)1 : (byte)0,
            enableIceUdpMux = options.EnableIceUdpMux ? (byte)1 : (byte)0,
            disableAutoNegotiation = options.DisableAutoNegotiation ? (byte)1 : (byte)0,
            forceMediaTransport = options.ForceMediaTransport ? (byte)1 : (byte)0,
            portRangeBegin = options.PortRangeBegin,
            portRangeEnd = options.PortRangeEnd,
            mtu = options.Mtu,
            maxMessageSize = options.MaxMessageSize,
            disableFingerprintVerification = options.DisableFingerprintVerification ? (byte)1 : (byte)0,
        };

        var allocations = new List<IntPtr>();
        try
        {
            if (options.IceServers.Length > 0)
            {
                IntPtr serverArray = Marshal.AllocHGlobal(IntPtr.Size * options.IceServers.Length);
                allocations.Add(serverArray);
                for (int i = 0; i < options.IceServers.Length; i++)
                {
                    IntPtr serverPtr = NativeString.AllocUtf8(options.IceServers[i]);
                    allocations.Add(serverPtr);
                    Marshal.WriteIntPtr(serverArray, i * IntPtr.Size, serverPtr);
                }
                config.iceServers = serverArray;
                config.iceServersCount = options.IceServers.Length;
            }
            config.proxyServer = NativeString.AllocUtf8(options.ProxyServer);
            allocations.Add(config.proxyServer);
            config.bindAddress = NativeString.AllocUtf8(options.BindAddress);
            allocations.Add(config.bindAddress);
            config.certificatePemFile = NativeString.AllocUtf8(options.CertificatePemFile);
            allocations.Add(config.certificatePemFile);
            config.keyPemFile = NativeString.AllocUtf8(options.KeyPemFile);
            allocations.Add(config.keyPemFile);
            config.keyPemPass = NativeString.AllocUtf8(options.KeyPemPass);
            allocations.Add(config.keyPemPass);

            int newId;
            NativeConfiguration* cfg = &config;
            newId = NativeMethods.rtcCreatePeerConnection(cfg);
            if (newId < 0)
                throw new DataChannelException("rtcCreatePeerConnection", newId);
            id = newId;
        }
        finally
        {
            foreach (IntPtr allocation in allocations)
                NativeString.Free(allocation);
        }

        NativeLifetime.Register();
        lifetimeRegistered = true;
        try
        {
            handle = GCHandle.Alloc(this);
            handleAllocated = true;
            NativeMethods.rtcSetUserPointer(id, (void*)GCHandle.ToIntPtr(handle));
            NativeError.Check(NativeMethods.rtcSetLocalDescriptionCallback(id, &OnLocalDescription), "rtcSetLocalDescriptionCallback");
            NativeError.Check(NativeMethods.rtcSetLocalCandidateCallback(id, &OnLocalCandidate), "rtcSetLocalCandidateCallback");
            NativeError.Check(NativeMethods.rtcSetStateChangeCallback(id, &OnStateChanged), "rtcSetStateChangeCallback");
            NativeError.Check(NativeMethods.rtcSetIceStateChangeCallback(id, &OnIceStateChanged), "rtcSetIceStateChangeCallback");
            NativeError.Check(NativeMethods.rtcSetGatheringStateChangeCallback(id, &OnGatheringStateChanged), "rtcSetGatheringStateChangeCallback");
            NativeError.Check(NativeMethods.rtcSetSignalingStateChangeCallback(id, &OnSignalingStateChanged), "rtcSetSignalingStateChangeCallback");
            NativeError.Check(NativeMethods.rtcSetDataChannelCallback(id, &OnIncomingDataChannel), "rtcSetDataChannelCallback");
        }
        catch
        {
            try
            {
                NativeMethods.rtcDeletePeerConnection(id);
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
            GC.SuppressFinalize(this);
            throw;
        }
    }

    /// <summary>Finalizer safety net; prefer explicit Dispose.</summary>
    ~PeerConnection()
    {
        Dispose();
    }

    /// <summary>
    /// Native identifier. The same id is used by the generated
    /// Maxine.DataChannel.Native.Rtc bindings, so an id obtained here may
    /// be passed to generated calls (and vice versa) while this wrapper
    /// object owns the native object. Do not delete the native object
    /// through another layer while holding this wrapper.
    /// </summary>
    public int Id => id;

    /// <summary>True after Dispose has begun. Last-known state properties remain readable.</summary>
    public bool IsDisposed => Volatile.Read(ref disposed) != 0;

    /// <summary>Last known peer connection state (updated by callback; polling-safe after Dispose).</summary>
    public PeerConnectionState State => (PeerConnectionState)Volatile.Read(ref stateValue);

    /// <summary>Last known ICE state.</summary>
    public IceState IceState => (IceState)Volatile.Read(ref iceStateValue);

    /// <summary>Last known ICE gathering state.</summary>
    public IceGatheringState GatheringState => (IceGatheringState)Volatile.Read(ref gatheringStateValue);

    /// <summary>Last known signaling state.</summary>
    public SignalingState SignalingState => (SignalingState)Volatile.Read(ref signalingStateValue);

    /// <summary>
    /// Most recent local description received from the native layer, or
    /// null before negotiation produces one. Polling-safe after Dispose.
    /// </summary>
    public SessionDescription? LocalDescription => Volatile.Read(ref lastLocalDescription);

    /// <summary>
    /// Snapshot of locally gathered ICE candidates for the current
    /// gathering phase (cleared when a new gathering phase starts).
    /// Useful when not trickling candidates.
    /// </summary>
    public IceCandidateInfo[] LocalCandidates
    {
        get
        {
            lock (gate)
            {
                return localCandidates.ToArray();
            }
        }
    }

    /// <summary>Most recent exception thrown by an event handler on a native callback thread, if any.</summary>
    public Exception? LastCallbackException => Volatile.Read(ref lastCallbackException);

    /// <summary>Whether renegotiation is needed. Queries native state; throws ObjectDisposedException after Dispose.</summary>
    public bool NegotiationNeeded
    {
        get
        {
            ThrowIfDisposed();
            return NativeMethods.rtcIsNegotiationNeeded(id) != 0;
        }
    }

    /// <summary>Highest usable data channel stream id, per native rtcGetMaxDataChannelStream.</summary>
    public int MaxDataChannelStream
    {
        get
        {
            ThrowIfDisposed();
            int code = NativeMethods.rtcGetMaxDataChannelStream(id);
            if (code < 0)
                throw new DataChannelException("rtcGetMaxDataChannelStream", code);
            return code;
        }
    }

    /// <summary>
    /// Remote peer maximum message size from its description, or
    /// Int32.MaxValue when the remote advertises no limit.
    /// </summary>
    public int RemoteMaxMessageSize
    {
        get
        {
            ThrowIfDisposed();
            int code = NativeMethods.rtcGetRemoteMaxMessageSize(id);
            return code < 0 ? int.MaxValue : code;
        }
    }

    /// <summary>Local ICE address once selected, or null when not yet available.</summary>
    public string? LocalAddress
    {
        get
        {
            ThrowIfDisposed();
            return FetchLocalAddress();
        }
    }

    private unsafe string? FetchLocalAddress()
    {
        return NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetLocalAddress(id, (sbyte*)buffer, size), "rtcGetLocalAddress");
    }

    /// <summary>Remote ICE address once selected, or null when not yet available.</summary>
    public string? RemoteAddress
    {
        get
        {
            ThrowIfDisposed();
            return FetchRemoteAddress();
        }
    }

    private unsafe string? FetchRemoteAddress()
    {
        return NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetRemoteAddress(id, (sbyte*)buffer, size), "rtcGetRemoteAddress");
    }

    /// <summary>
    /// Initiates local description generation and completes with the
    /// description delivered to LocalDescriptionReceived. Type null
    /// autodetects: an offer when no remote description is set, an
    /// answer (or pranswer completion) after one. Throws
    /// InvalidOperationException when another local description request
    /// is already in flight; signaling operations are serialized. If
    /// the token cancels, the await is cancelled but the in-flight slot
    /// stays occupied until the native description arrives (or the
    /// connection fails or is disposed), so a follow-up request cannot
    /// accidentally receive the cancelled request's description.
    /// </summary>
    public unsafe Task<SessionDescription> SetLocalDescriptionAsync(string? type = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ThrowIfClosed();
        if (type is not null)
        {
            if (type.Length == 0)
                throw new ArgumentException("Description type must be non-empty or null.", nameof(type));
            if (string.Equals(type, SessionDescription.Rollback, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use Rollback() for rollback; it produces no local description.", nameof(type));
        }
        cancellationToken.ThrowIfCancellationRequested();

        Task<SessionDescription> pending = RegisterPendingLocalDescription(cancellationToken);

        IntPtr typePtr = NativeString.AllocUtf8(type);
        int code;
        try
        {
            sbyte* typeBytes = (sbyte*)typePtr;
            code = NativeMethods.rtcSetLocalDescription(id, typeBytes);
        }
        finally
        {
            NativeString.Free(typePtr);
        }
        if (code != NativeError.Success)
        {
            ClearPendingLocalDescription();
            throw new DataChannelException("rtcSetLocalDescription", code);
        }
        return pending;
    }

    /// <summary>Generates a local offer description. See SetLocalDescriptionAsync.</summary>
    public Task<SessionDescription> CreateOfferAsync(CancellationToken cancellationToken = default)
    {
        return SetLocalDescriptionAsync(SessionDescription.Offer, cancellationToken);
    }

    /// <summary>
    /// Generates a local answer with autodetected type after a remote
    /// offer has been set through SetRemoteDescription. See
    /// SetLocalDescriptionAsync.
    /// </summary>
    public Task<SessionDescription> CreateAnswerAsync(CancellationToken cancellationToken = default)
    {
        return SetLocalDescriptionAsync(null, cancellationToken);
    }

    private Task<SessionDescription> RegisterPendingLocalDescription(CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<SessionDescription>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (localDescriptionInFlight)
                throw new InvalidOperationException("A local description request is already in flight. Signaling operations must be serialized.");
            localDescriptionInFlight = true;
            pendingLocalDescription = completion;
        }
        if (!cancellationToken.CanBeCanceled)
            return completion.Task;
        return AwaitPendingLocalDescriptionAsync(completion, cancellationToken);
    }

    private static async Task<SessionDescription> AwaitPendingLocalDescriptionAsync(TaskCompletionSource<SessionDescription> completion, CancellationToken cancellationToken)
    {
        CancellationTokenRegistration registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        try
        {
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            registration.Dispose();
        }
    }

    private void ClearPendingLocalDescription()
    {
        lock (gate)
        {
            pendingLocalDescription = null;
            localDescriptionInFlight = false;
        }
    }

    private void FaultPendingLocalDescription(Exception error)
    {
        TaskCompletionSource<SessionDescription>? completion;
        lock (gate)
        {
            completion = pendingLocalDescription;
            pendingLocalDescription = null;
            localDescriptionInFlight = false;
        }
        completion?.TrySetException(error);
    }

    /// <summary>
    /// Sets the remote description received over the signaling channel.
    /// With automatic negotiation (the default) the library then
    /// generates a local answer delivered to LocalDescriptionReceived;
    /// call SetRemoteDescriptionAndCreateAnswerAsync to receive that
    /// answer as a task instead. The remote description may be a full
    /// description or, for trickle flows, a partial one; candidates are
    /// added separately through AddRemoteCandidate.
    /// </summary>
    public unsafe void SetRemoteDescription(SessionDescription remote)
    {
        ArgumentNullException.ThrowIfNull(remote);
        ValidateRemoteDescription(remote);
        ThrowIfDisposed();
        ThrowIfClosed();

        IntPtr sdpPtr = NativeString.AllocUtf8(remote.Sdp);
        IntPtr typePtr = NativeString.AllocUtf8(remote.Type);
        try
        {
            sbyte* sdpBytes = (sbyte*)sdpPtr;
            sbyte* typeBytes = (sbyte*)typePtr;
            int code = NativeMethods.rtcSetRemoteDescription(id, sdpBytes, typeBytes);
            NativeError.Check(code, "rtcSetRemoteDescription");
        }
        finally
        {
            NativeString.Free(sdpPtr);
            NativeString.Free(typePtr);
        }
    }

    /// <summary>
    /// Sets a remote offer and completes with the automatically
    /// generated local answer. Requires automatic negotiation: with
    /// DisableAutoNegotiation enabled no answer is generated
    /// automatically, so use SetRemoteDescription followed by
    /// CreateAnswerAsync instead (this method throws
    /// InvalidOperationException in manual mode rather than hanging).
    /// </summary>
    public Task<SessionDescription> SetRemoteDescriptionAndCreateAnswerAsync(SessionDescription remote, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(remote);
        ValidateRemoteDescription(remote);
        ThrowIfDisposed();
        ThrowIfClosed();
        if (disableAutoNegotiation)
            throw new InvalidOperationException("SetRemoteDescriptionAndCreateAnswerAsync requires automatic negotiation. Use SetRemoteDescription followed by CreateAnswerAsync in manual negotiation mode.");
        cancellationToken.ThrowIfCancellationRequested();

        Task<SessionDescription> answer = RegisterPendingLocalDescription(cancellationToken);
        try
        {
            SetRemoteDescription(remote);
        }
        catch
        {
            ClearPendingLocalDescription();
            throw;
        }
        return answer;
    }

    /// <summary>
    /// Adds a trickled remote ICE candidate. Requires a remote
    /// description to have been set first (native validation failure is
    /// surfaced as DataChannelException). Mid null means autodetect.
    /// </summary>
    public unsafe void AddRemoteCandidate(string candidate, string? mid = null)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            throw new ArgumentException("Candidate must be a non-empty SDP candidate string.", nameof(candidate));
        ThrowIfDisposed();
        ThrowIfClosed();

        IntPtr candidatePtr = NativeString.AllocUtf8(candidate);
        IntPtr midPtr = NativeString.AllocUtf8(mid);
        try
        {
            sbyte* candidateBytes = (sbyte*)candidatePtr;
            sbyte* midBytes = (sbyte*)midPtr;
            int code = NativeMethods.rtcAddRemoteCandidate(id, candidateBytes, midBytes);
            NativeError.Check(code, "rtcAddRemoteCandidate");
        }
        finally
        {
            NativeString.Free(candidatePtr);
            NativeString.Free(midPtr);
        }
    }

    /// <summary>Adds a trickled remote ICE candidate. See the string overload.</summary>
    public void AddRemoteCandidate(IceCandidateInfo candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        AddRemoteCandidate(candidate.Candidate, candidate.Mid);
    }

    /// <summary>
    /// Rolls back an in-progress local negotiation (equivalent to
    /// setting a local description of type "rollback"). Any pending
    /// local description request is faulted with
    /// InvalidOperationException because rollback produces no local
    /// description. Synchronous; completion is observed through
    /// SignalingStateChanged.
    /// </summary>
    public unsafe void Rollback()
    {
        ThrowIfDisposed();
        ThrowIfClosed();
        FaultPendingLocalDescription(new InvalidOperationException("Local negotiation was rolled back."));

        IntPtr typePtr = NativeString.AllocUtf8(SessionDescription.Rollback);
        try
        {
            sbyte* typeBytes = (sbyte*)typePtr;
            int code = NativeMethods.rtcSetLocalDescription(id, typeBytes);
            NativeError.Check(code, "rtcSetLocalDescription(rollback)");
        }
        finally
        {
            NativeString.Free(typePtr);
        }
    }

    /// <summary>
    /// Current native local description, or null when none exists yet.
    /// Prefer the LocalDescriptionReceived event or the LocalDescription
    /// last-known property for push-based flows; this poll is for
    /// copy-paste style and non-trickle flows that serialize the whole
    /// description after gathering completes.
    /// </summary>
    public unsafe SessionDescription? GetLocalDescription()
    {
        ThrowIfDisposed();
        string? sdp = NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetLocalDescription(id, (sbyte*)buffer, size), "rtcGetLocalDescription");
        if (sdp is null)
            return null;
        string? type = NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetLocalDescriptionType(id, (sbyte*)buffer, size), "rtcGetLocalDescriptionType");
        return new SessionDescription(sdp, type ?? string.Empty);
    }

    /// <summary>Current native remote description, or null when none has been set.</summary>
    public unsafe SessionDescription? GetRemoteDescription()
    {
        ThrowIfDisposed();
        string? sdp = NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetRemoteDescription(id, (sbyte*)buffer, size), "rtcGetRemoteDescription");
        if (sdp is null)
            return null;
        string? type = NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetRemoteDescriptionType(id, (sbyte*)buffer, size), "rtcGetRemoteDescriptionType");
        return new SessionDescription(sdp, type ?? string.Empty);
    }

    private static void ValidateRemoteDescription(SessionDescription remote)
    {
        if (string.IsNullOrWhiteSpace(remote.Sdp))
            throw new ArgumentException("Remote SDP must be non-empty.", nameof(remote));
        if (string.IsNullOrWhiteSpace(remote.Type))
            throw new ArgumentException("Remote description type must be non-empty.", nameof(remote));
    }

    /// <summary>
    /// Creates a data channel. The channel opens once the peer
    /// connection connects; with automatic negotiation this call also
    /// triggers offer generation (see LocalDescriptionReceived). Throws
    /// DataChannelException on native failure, in which case no wrapper
    /// object escapes.
    /// </summary>
    public unsafe DataChannel CreateDataChannel(string label, DataChannelOptions? options = null)
    {
        ThrowIfDisposed();
        ThrowIfClosed();
        options ??= new DataChannelOptions();
        OptionsValidation.ValidateDataChannelOptions(options, label);

        var init = new NativeDataChannelInit
        {
            reliability = new NativeReliability
            {
                unordered = options.Reliability.Unordered ? (byte)1 : (byte)0,
                unreliable = options.Reliability.Unreliable ? (byte)1 : (byte)0,
                maxPacketLifeTime = options.Reliability.MaxPacketLifeTimeMs,
                maxRetransmits = options.Reliability.MaxRetransmits,
            },
            negotiated = options.Negotiated ? (byte)1 : (byte)0,
            manualStream = options.ManualStream ? (byte)1 : (byte)0,
            stream = options.Stream,
        };

        IntPtr labelPtr = NativeString.AllocUtf8(label);
        IntPtr protocolPtr = NativeString.AllocUtf8(options.Protocol);
        int dcId;
        try
        {
            init.protocol = protocolPtr;
            sbyte* labelBytes = (sbyte*)labelPtr;
            NativeDataChannelInit* initPtr = &init;
            dcId = NativeMethods.rtcCreateDataChannelEx(id, labelBytes, initPtr);
        }
        finally
        {
            NativeString.Free(labelPtr);
            NativeString.Free(protocolPtr);
        }
        if (dcId < 0)
            throw new DataChannelException("rtcCreateDataChannelEx", dcId);

        DataChannel channel;
        try
        {
            channel = new DataChannel(this, dcId, label, options.Protocol ?? string.Empty, options.Reliability, options.BufferedAmountLowThreshold);
        }
        catch
        {
            try
            {
                NativeMethods.rtcDeleteDataChannel(dcId);
            }
            catch
            {
            }
            throw;
        }

        if (!TryRegisterChannel(channel))
        {
            channel.Dispose();
            throw new ObjectDisposedException(nameof(PeerConnection));
        }
        channel.Activate();
        return channel;
    }

    internal bool TryRegisterChannel(DataChannel channel)
    {
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0)
                return false;
            channels.Add(channel);
            return true;
        }
    }

    internal void UnregisterChannel(DataChannel channel)
    {
        lock (gate)
        {
            channels.Remove(channel);
        }
    }

    /// <summary>
    /// Closes the peer connection and, with it, all of its data
    /// channels (their Closed events fire). The wrapper object remains
    /// disposable afterwards; signaling and channel creation fail with
    /// InvalidOperationException once closed. Idempotent. Prefer
    /// Dispose for full teardown. Close does not throw for an already
    /// closed connection.
    /// </summary>
    public void Close()
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        if (Interlocked.Exchange(ref closeRequested, 1) != 0)
            return;
        FaultPendingLocalDescription(new InvalidOperationException("The peer connection was closed before a local description was generated."));
        int code = NativeMethods.rtcClosePeerConnection(id);
        NativeError.Check(code, "rtcClosePeerConnection");
    }

    /// <summary>
    /// Disposes all data channels first, then deletes the native peer
    /// connection, then releases the callback handle. Idempotent and
    /// non-throwing. When called from inside any native callback on
    /// this connection or its channels, native deletion is deferred to
    /// a background thread (native deletes block until callbacks
    /// return); use DisposeAsync to await that deferred deletion from
    /// outside callbacks. Never block synchronously on DisposeAsync
    /// from inside a callback handler.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        GC.SuppressFinalize(this);
        FaultPendingLocalDescription(new ObjectDisposedException(nameof(PeerConnection)));

        DataChannel[] snapshot;
        lock (gate)
        {
            snapshot = channels.ToArray();
        }

        if (CallbackContext.IsInCallback)
        {
            lock (disposeGate)
            {
                deferredDelete = Task.Run(() => DeleteNativeAfterChildren(snapshot));
            }
            return;
        }
        DeleteNativeAfterChildren(snapshot);
    }

    /// <summary>
    /// Disposes and completes when any deferred native deletion has
    /// finished. Safe to await from application threads; awaiting it (or
    /// blocking on it) from inside a callback handler deadlocks by
    /// design of the native library, because deferred deletion waits
    /// for the handler to return.
    /// </summary>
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

    private void DeleteNativeAfterChildren(DataChannel[] snapshot)
    {
        foreach (DataChannel channel in snapshot)
        {
            try
            {
                channel.Dispose();
            }
            catch
            {
                // Disposal is best-effort and must not throw.
            }
        }
        try
        {
            NativeMethods.rtcDeletePeerConnection(id);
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
            throw new ObjectDisposedException(nameof(PeerConnection));
    }

    private void ThrowIfClosed()
    {
        if (Volatile.Read(ref closeRequested) != 0)
            throw new InvalidOperationException("The peer connection is closed. Create a new PeerConnection to renegotiate.");
    }

    internal void ReportCallbackException(Exception exception)
    {
        Volatile.Write(ref lastCallbackException, exception);
        EventDispatch.SafeRaiseCallbackException(CallbackException, this, exception);
    }

    internal int IncomingBufferedAmountLowThreshold => incomingBufferedAmountLowThreshold;

    private static unsafe PeerConnection? Resolve(void* ptr)
    {
        if (ptr is null)
            return null;
        object? target = GCHandle.FromIntPtr((IntPtr)ptr).Target;
        return target as PeerConnection;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe void OnLocalDescription(int pc, sbyte* sdp, sbyte* type, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is null)
                return;
            self.HandleLocalDescription(NativeString.PtrToUtf8(sdp), NativeString.PtrToUtf8(type));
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
    private static unsafe void OnLocalCandidate(int pc, sbyte* cand, sbyte* mid, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is null)
                return;
            string midText = NativeString.PtrToUtf8(mid);
            self.HandleLocalCandidate(NativeString.PtrToUtf8(cand), midText.Length == 0 ? null : midText);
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
    private static unsafe void OnStateChanged(int pc, Native.rtcState state, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleStateChanged((PeerConnectionState)(int)state);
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
    private static unsafe void OnIceStateChanged(int pc, Native.rtcIceState state, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleIceStateChanged((IceState)(int)state);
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
    private static unsafe void OnGatheringStateChanged(int pc, Native.rtcGatheringState state, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleGatheringStateChanged((IceGatheringState)(int)state);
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
    private static unsafe void OnSignalingStateChanged(int pc, Native.rtcSignalingState state, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleSignalingStateChanged((SignalingState)(int)state);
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
    private static unsafe void OnIncomingDataChannel(int pc, int dc, void* ptr)
    {
        CallbackContext.Enter();
        PeerConnection? self = null;
        try
        {
            self = Resolve(ptr);
            if (self is not null)
                self.HandleIncomingDataChannel(dc);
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

    private void HandleLocalDescription(string sdp, string type)
    {
        var description = new SessionDescription(sdp, type);
        TaskCompletionSource<SessionDescription>? completion;
        lock (gate)
        {
            lastLocalDescription = description;
            completion = pendingLocalDescription;
            pendingLocalDescription = null;
            localDescriptionInFlight = false;
        }
        completion?.TrySetResult(description);
        EventDispatch.Raise(LocalDescriptionReceived, this, new LocalDescriptionEventArgs(description), ReportCallbackException);
    }

    private void HandleLocalCandidate(string candidate, string? mid)
    {
        var info = new IceCandidateInfo(candidate, mid);
        lock (gate)
        {
            localCandidates.Add(info);
        }
        EventDispatch.Raise(IceCandidateReceived, this, new IceCandidateEventArgs(info), ReportCallbackException);
    }

    private void HandleStateChanged(PeerConnectionState current)
    {
        PeerConnectionState previous;
        lock (gate)
        {
            previous = (PeerConnectionState)stateValue;
            stateValue = (int)current;
        }
        EventDispatch.Raise(StateChanged, this, new PeerConnectionStateChangedEventArgs(previous, current), ReportCallbackException);
        if (current == PeerConnectionState.Failed || current == PeerConnectionState.Closed)
        {
            FaultPendingLocalDescription(new InvalidOperationException("The peer connection entered the " + current + " state before a local description was generated."));
        }
    }

    private void HandleIceStateChanged(IceState current)
    {
        IceState previous;
        lock (gate)
        {
            previous = (IceState)iceStateValue;
            iceStateValue = (int)current;
        }
        EventDispatch.Raise(IceStateChanged, this, new IceStateChangedEventArgs(previous, current), ReportCallbackException);
    }

    private void HandleGatheringStateChanged(IceGatheringState current)
    {
        IceGatheringState previous;
        lock (gate)
        {
            previous = (IceGatheringState)gatheringStateValue;
            gatheringStateValue = (int)current;
            if (current == IceGatheringState.InProgress)
                localCandidates.Clear();
        }
        EventDispatch.Raise(GatheringStateChanged, this, new IceGatheringStateChangedEventArgs(previous, current), ReportCallbackException);
    }

    private void HandleSignalingStateChanged(SignalingState current)
    {
        SignalingState previous;
        lock (gate)
        {
            previous = (SignalingState)signalingStateValue;
            signalingStateValue = (int)current;
        }
        EventDispatch.Raise(SignalingStateChanged, this, new SignalingStateChangedEventArgs(previous, current), ReportCallbackException);
    }

    private unsafe void HandleIncomingDataChannel(int dcId)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            try
            {
                NativeMethods.rtcDeleteDataChannel(dcId);
            }
            catch
            {
            }
            return;
        }

        string label = NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetDataChannelLabel(dcId, (sbyte*)buffer, size), "rtcGetDataChannelLabel") ?? string.Empty;
        string protocol = NativeString.GetOrNull((buffer, size) => NativeMethods.rtcGetDataChannelProtocol(dcId, (sbyte*)buffer, size), "rtcGetDataChannelProtocol") ?? string.Empty;
        DataChannelReliability reliability = DataChannelReliability.ReliableOrdered;
        var nativeReliability = new NativeReliability();
        int reliabilityCode;
        NativeReliability* reliabilityPtr = &nativeReliability;
        reliabilityCode = NativeMethods.rtcGetDataChannelReliability(dcId, reliabilityPtr);
        if (reliabilityCode == NativeError.Success)
        {
            reliability = new DataChannelReliability(
                unordered: nativeReliability.unordered != 0,
                unreliable: nativeReliability.unreliable != 0,
                maxPacketLifeTimeMs: nativeReliability.maxPacketLifeTime,
                maxRetransmits: nativeReliability.maxRetransmits);
        }

        DataChannel channel;
        try
        {
            channel = new DataChannel(this, dcId, label, protocol, reliability, incomingBufferedAmountLowThreshold);
        }
        catch (Exception ex)
        {
            ReportCallbackException(ex);
            try
            {
                NativeMethods.rtcDeleteDataChannel(dcId);
            }
            catch
            {
            }
            return;
        }

        if (!TryRegisterChannel(channel))
        {
            channel.Dispose();
            return;
        }
        EventDispatch.Raise(DataChannelReceived, this, new DataChannelEventArgs(channel), ReportCallbackException);
        channel.Activate();
    }
}
