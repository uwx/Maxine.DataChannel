# Maxine.DataChannel high-level API

Safe, idiomatic C# wrapper over the libdatachannel C API for WebRTC peer
connections and data channels: signaling, ICE trickle, reliability modes,
send/receive, backpressure, and deterministic disposal. No media tracks
and no WebSockets (see "Out of scope" below).

## Files

- `PeerConnection.cs` — `PeerConnection`, signaling, channel creation,
  connection disposal.
- `DataChannel.cs` — `DataChannel`, `DataChannelMessage`, send/receive,
  `Close`/`Dispose`.
- `Options.cs` — `PeerConnectionOptions`, `DataChannelOptions`,
  `DataChannelReliability` (ordered/reliable defaults, partial
  reliability, best-effort presets).
- `Signaling.cs` — `SessionDescription`, `IceCandidateInfo`.
- `Enums.cs` — state enums mirroring `rtcState`/`rtcIceState`/etc.
- `DataChannelException.cs` — native `RTC_ERR_*` mapping, callback
  exception event args.
- `DataChannelRuntime.cs` — logging, `Preload`, thread pool size,
  guarded `Cleanup`.
- `NativeMethods.cs` — thin forwards to the generated `Native.Rtc` bindings (only the used subset, plus layout-identical local structs).
- `CallbackDispatch.cs` — internal callback-context, event dispatch,
  and native string/byte conversion helpers.

Namespace: `Maxine.DataChannel`. Target framework comes from the project
file (net8.0); the folder adds no package dependencies.

## Integration with the generated bindings

All native calls in this folder go through `NativeMethods.cs`, whose
methods are one-line forwards to the ClangSharp-generated bindings in
`Maxine.DataChannel.Native` (`Rtc` static class, `datachannel` library,
Cdecl, entry points spelled exactly as in C). There are no duplicate
P/Invoke declarations in this folder: the generated class remains the
single declaration site, and `NativeMethods` only narrows the surface
to the subset the wrapper uses (the three interop structs are kept
local for convenient field spelling and are layout-identical to
`rtcConfiguration`, `rtcDataChannelInit`, and `rtcReliability`, whose
pointers are cast at the forwarding boundary).

`PeerConnection.Id` and `DataChannel.Id` expose the shared native id
space, so an object created through this wrapper can be referenced
from generated-binding calls (and vice versa) while the owning wrapper
is alive — but never delete a native object through a second layer
while its wrapper lives.

The pinned interop surface is upstream **libdatachannel v0.25.0**
(`native/headers/rtc/rtc.h`, `RTC_VERSION "0.25.0"`), function for
function the subset listed in `NativeMethods.cs`, including the v0.25
trailing `disableFingerprintVerification` field in `rtcConfiguration`
(harmless against older headers) and C `bool` returns imported as
`byte` (matching the generated bindings).

If the generator is re-run with different naming or options, only
`NativeMethods.cs` should need adjustment: update its forwarding
bodies (and, if struct layouts ever change, the three local structs)
to the new generated surface. Callback trampolines are
`[UnmanagedCallersOnly]` Cdecl static methods matching the generated
function-pointer callback types, so they need no change.

The native shared library must be named so the loader finds
`datachannel` (for example `datachannel.dll`, `libdatachannel.so`, or
`libdatachannel.dylib` depending on platform naming rules of the
importer). Packaging of the native binary is the project file's job,
not this folder's.

## Lifecycle rules (from the upstream C API)

- Create: `rtcCreatePeerConnection` / `rtcCreateDataChannelEx` return
  positive ids from one shared, monotonically increasing id space.
- Close is not delete: `rtcClosePeerConnection` / `rtcClose` shut the
  object down (closed callbacks fire) but the id stays allocated until
  `rtcDeletePeerConnection` / `rtcDeleteDataChannel`. The wrapper's
  `Close()` maps to close; `Dispose()` maps to close-plus-delete.
- Delete blocks: upstream guarantees a delete call blocks until all
  scheduled callbacks for that object return (except a callback it is
  itself invoked from), and no callback for the object runs after it
  returns. The wrapper relies on this to free the `GCHandle` passed as
  the native user pointer only after delete returns.
- Children before parents: the wrapper deletes data channels before
  their peer connection (mirroring the upstream copy-paste example).
- `rtcCleanup` destroys everything still registered in the native
  global maps and blocks until all callbacks return; it must never run
  inside a callback. `DataChannelRuntime.Cleanup` enforces this by
  refusing while wrapper objects live or a callback is on the stack.

## Threading and callbacks

- All events (`StateChanged`, `LocalDescriptionReceived`,
  `IceCandidateReceived`, `DataChannelReceived`, and every
  `DataChannel` event) run on native library threads, serialized per
  data channel but concurrent across channels/connections. Keep
  handlers short; never block them.
- An exception in a handler is caught by the trampoline, stored in
  `LastCallbackException`, and raised again on `CallbackException`.
  Exceptions never cross into native code. One throwing handler does
  not stop later handlers.
- Message payloads are copied inside the callback before dispatch
  (native buffers die with the callback), so handlers own their copy.
  One allocation per received message is unavoidable for a safe API.
- Disposing from inside a handler is safe: disposal marks the object
  disposed immediately, but native deletion is deferred to a
  background thread because a blocking delete would wait for the very
  handler that requested it. `DisposeAsync` awaits deferred deletion
  from application threads; never await it (or block on it) inside a
  handler.
- `Close()` may raise `Closed` synchronously on the calling thread.

## Signaling flows

Offerer (automatic negotiation, the default):

1. `new PeerConnection(options)`, subscribe to events.
2. `CreateDataChannel(label)` triggers a local offer description:
   await `CreateOfferAsync()`, or observe `LocalDescriptionReceived`.
3. Trickle `IceCandidateReceived` to the peer, or wait for
   `GatheringState == Complete` and send one `GetLocalDescription()`.
4. `SetRemoteDescription(answer)`, then `AddRemoteCandidate` per
   trickled candidate (after the remote description is set).

Answerer (automatic negotiation):

1. `new PeerConnection(options)`, subscribe to `DataChannelReceived`
   **synchronously** (see buffering note below).
2. `await SetRemoteDescriptionAndCreateAnswerAsync(offer)` registers
   the pending-description slot before setting the remote description,
   so the automatically generated answer completes the task. Send the
   answer SDP/type back over signaling.
3. Add trickled candidates as they arrive.

Manual negotiation (`DisableAutoNegotiation = true`): the library
generates nothing on its own. After creating channels and after each
`SetRemoteDescription`, drive `SetLocalDescriptionAsync` /
`CreateOfferAsync` / `CreateAnswerAsync` explicitly. This is the mode
for renegotiation and for adding channels later. In manual mode, only
one local-description request may be in flight; cancelling the await
does not free the slot until the description arrives (or the
connection fails or is disposed), preventing a stale description from
being delivered to the next request. `Rollback()` faults any pending
request and rolls back synchronously.

Incoming channels: events arriving before the `DataChannelReceived`
handler returns (open, early messages, errors) are buffered per channel
and replayed in order immediately after the handler returns, so
subscribing synchronously in that handler loses nothing. Locally
created channels are activated before `CreateDataChannel` returns.

## Sending, receiving, backpressure

- Binary: `Send(ReadOnlySpan<byte>)`, `TrySend(...)`,
  `SendAsync(ReadOnlyMemory<byte>, ct)`.
- Text: `Send(string)`, `TrySend(string)`,
  `SendTextAsync(string, ct)`. Text uses the native string path
  (negative size), so the remote peer observes a real text message.
  Received text arrives with `DataChannelMessage.IsText == true`;
  use `.Text` to decode.
- Synchronous `Send`/`TrySend` never wait: the native layer buffers.
  That is correct for handler replies and small control messages, and
  a footgun for bulk transfer.
- `SendAsync` applies backpressure with no polling: it serializes
  callers, then waits until `BufferedAmount` is at or below
  `BufferedAmountLowThreshold` (native buffered-amount-low callback),
  then sends. Default threshold 0 waits for a full drain; raise it to
  keep the pipe fuller at the cost of more native buffering. Closing
  or disposing faults outstanding waits instead of hanging them.
- Size checks compare against the channel maximum from the native
  layer (`Int32.MaxValue` when unlimited). A send racing a close can
  still be dropped silently by the library (its send reports success
  either way); use `Opened`/`Closed`/`IsOpen` for liveness.
- Receiving is the native message-callback model only. The pull model
  (`rtcReceiveMessage`) is mutually exclusive upstream and unused
  here, so a channel never mixes the two.

## Example

```csharp
DataChannelRuntime.Initialize(RtcLogLevel.Warning);
DataChannelRuntime.Preload();

using var pc = new PeerConnection(new PeerConnectionOptions
{
    IceServers = ["stun:stun.example.org"],
});

pc.IceCandidateReceived += (_, e) => SendSignalingCandidate(e.Candidate);
pc.DataChannelReceived += (_, e) =>
{
    e.Channel.MessageReceived += (_, m) => Echo(e.Channel, m.Message);
};

DataChannel dc = pc.CreateDataChannel("game", new DataChannelOptions
{
    Reliability = DataChannelReliability.BestEffortUnordered,
    BufferedAmountLowThreshold = 64 * 1024,
});
dc.Opened += (_, _) => _ = dc.SendTextAsync("hello");
SessionDescription offer = await pc.CreateOfferAsync();
SendSignalingDescription(offer);
// ... await answer, then pc.SetRemoteDescription(answer);
await dc.SendAsync(payload.AsMemory(), cancellationToken);
```

## Out of scope

Media tracks, media packetizers/interceptors, WebSocket client/server,
`rtcSetSctpSettings`, and the pull-based receive API are intentionally
not wrapped. They are available through the generated `Native.Rtc`
bindings using the ids exposed here.
