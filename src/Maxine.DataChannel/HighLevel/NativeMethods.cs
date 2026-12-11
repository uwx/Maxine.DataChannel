// Thin forwarding layer over the ClangSharp-generated bindings
// (Maxine.DataChannel.Native.Rtc, libdatachannel v0.25.0 C API).
//
// This class exists so the high-level wrapper depends on its own narrow
// internal signatures (byte-sized string pointers are sbyte* here to
// match the generated surface exactly, callback parameters are
// unmanaged function pointers, and the three interop structs below keep
// the field-for-field layout of rtcConfiguration, rtcDataChannelInit,
// and rtcReliability) while the actual P/Invoke declarations live in
// exactly one place: the generated Rtc class. Every method here is a
// one-line forward; struct pointers are cast between the local struct
// and its generated counterpart, which is layout-identical (IntPtr and
// sbyte* are the same size, enums are int-sized, C bool fields are byte
// in both). If the generator is re-run with different naming, only this
// file needs to change.
//
// Callback trampolines in PeerConnection/DataChannel are
// [UnmanagedCallersOnly] Cdecl static methods whose addresses are passed
// directly, matching the generated delegate* unmanaged[Cdecl] types
// (including generated state enums for state-change callbacks).

using System;
using System.Runtime.InteropServices;

namespace Maxine.DataChannel;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeConfiguration
{
    public IntPtr iceServers;
    public int iceServersCount;
    public IntPtr proxyServer;
    public IntPtr bindAddress;
    public int certificateType;
    public IntPtr certificatePemFile;
    public IntPtr keyPemFile;
    public IntPtr keyPemPass;
    public int iceTransportPolicy;
    public byte enableIceTcp;
    public byte enableIceUdpMux;
    public byte disableAutoNegotiation;
    public byte forceMediaTransport;
    public ushort portRangeBegin;
    public ushort portRangeEnd;
    public int mtu;
    public int maxMessageSize;
    public byte disableFingerprintVerification;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeReliability
{
    public byte unordered;
    public byte unreliable;
    public uint maxPacketLifeTime;
    public uint maxRetransmits;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeDataChannelInit
{
    public NativeReliability reliability;
    public IntPtr protocol;
    public byte negotiated;
    public byte manualStream;
    public ushort stream;
}

internal static unsafe class NativeMethods
{
    internal static void rtcInitLogger(Native.rtcLogLevel level, delegate* unmanaged[Cdecl]<Native.rtcLogLevel, sbyte*, void> cb)
        => Native.Rtc.rtcInitLogger(level, cb);

    internal static byte rtcPreload() => Native.Rtc.rtcPreload();

    internal static void rtcCleanup() => Native.Rtc.rtcCleanup();

    internal static int rtcSetThreadPoolSize(uint count) => Native.Rtc.rtcSetThreadPoolSize(count);

    internal static void rtcSetUserPointer(int id, void* ptr) => Native.Rtc.rtcSetUserPointer(id, ptr);

    internal static int rtcCreatePeerConnection(NativeConfiguration* config)
        => Native.Rtc.rtcCreatePeerConnection((Native.rtcConfiguration*)config);

    internal static int rtcClosePeerConnection(int pc) => Native.Rtc.rtcClosePeerConnection(pc);

    internal static int rtcDeletePeerConnection(int pc) => Native.Rtc.rtcDeletePeerConnection(pc);

    internal static int rtcSetLocalDescriptionCallback(int pc, delegate* unmanaged[Cdecl]<int, sbyte*, sbyte*, void*, void> cb)
        => Native.Rtc.rtcSetLocalDescriptionCallback(pc, cb);

    internal static int rtcSetLocalCandidateCallback(int pc, delegate* unmanaged[Cdecl]<int, sbyte*, sbyte*, void*, void> cb)
        => Native.Rtc.rtcSetLocalCandidateCallback(pc, cb);

    internal static int rtcSetStateChangeCallback(int pc, delegate* unmanaged[Cdecl]<int, Native.rtcState, void*, void> cb)
        => Native.Rtc.rtcSetStateChangeCallback(pc, cb);

    internal static int rtcSetIceStateChangeCallback(int pc, delegate* unmanaged[Cdecl]<int, Native.rtcIceState, void*, void> cb)
        => Native.Rtc.rtcSetIceStateChangeCallback(pc, cb);

    internal static int rtcSetGatheringStateChangeCallback(int pc, delegate* unmanaged[Cdecl]<int, Native.rtcGatheringState, void*, void> cb)
        => Native.Rtc.rtcSetGatheringStateChangeCallback(pc, cb);

    internal static int rtcSetSignalingStateChangeCallback(int pc, delegate* unmanaged[Cdecl]<int, Native.rtcSignalingState, void*, void> cb)
        => Native.Rtc.rtcSetSignalingStateChangeCallback(pc, cb);

    internal static int rtcSetDataChannelCallback(int pc, delegate* unmanaged[Cdecl]<int, int, void*, void> cb)
        => Native.Rtc.rtcSetDataChannelCallback(pc, cb);

    internal static int rtcSetLocalDescription(int pc, sbyte* type) => Native.Rtc.rtcSetLocalDescription(pc, type);

    internal static int rtcSetRemoteDescription(int pc, sbyte* sdp, sbyte* type) => Native.Rtc.rtcSetRemoteDescription(pc, sdp, type);

    internal static int rtcAddRemoteCandidate(int pc, sbyte* cand, sbyte* mid) => Native.Rtc.rtcAddRemoteCandidate(pc, cand, mid);

    internal static int rtcGetLocalDescription(int pc, sbyte* buffer, int size) => Native.Rtc.rtcGetLocalDescription(pc, buffer, size);

    internal static int rtcGetLocalDescriptionType(int pc, sbyte* buffer, int size) => Native.Rtc.rtcGetLocalDescriptionType(pc, buffer, size);

    internal static int rtcGetRemoteDescription(int pc, sbyte* buffer, int size) => Native.Rtc.rtcGetRemoteDescription(pc, buffer, size);

    internal static int rtcGetRemoteDescriptionType(int pc, sbyte* buffer, int size) => Native.Rtc.rtcGetRemoteDescriptionType(pc, buffer, size);

    internal static byte rtcIsNegotiationNeeded(int pc) => Native.Rtc.rtcIsNegotiationNeeded(pc);

    internal static int rtcGetMaxDataChannelStream(int pc) => Native.Rtc.rtcGetMaxDataChannelStream(pc);

    internal static int rtcGetRemoteMaxMessageSize(int pc) => Native.Rtc.rtcGetRemoteMaxMessageSize(pc);

    internal static int rtcGetLocalAddress(int pc, sbyte* buffer, int size) => Native.Rtc.rtcGetLocalAddress(pc, buffer, size);

    internal static int rtcGetRemoteAddress(int pc, sbyte* buffer, int size) => Native.Rtc.rtcGetRemoteAddress(pc, buffer, size);

    internal static int rtcSetOpenCallback(int id, delegate* unmanaged[Cdecl]<int, void*, void> cb)
        => Native.Rtc.rtcSetOpenCallback(id, cb);

    internal static int rtcSetClosedCallback(int id, delegate* unmanaged[Cdecl]<int, void*, void> cb)
        => Native.Rtc.rtcSetClosedCallback(id, cb);

    internal static int rtcSetErrorCallback(int id, delegate* unmanaged[Cdecl]<int, sbyte*, void*, void> cb)
        => Native.Rtc.rtcSetErrorCallback(id, cb);

    internal static int rtcSetMessageCallback(int id, delegate* unmanaged[Cdecl]<int, sbyte*, int, void*, void> cb)
        => Native.Rtc.rtcSetMessageCallback(id, cb);

    internal static int rtcSendMessage(int id, sbyte* data, int size) => Native.Rtc.rtcSendMessage(id, data, size);

    internal static int rtcClose(int id) => Native.Rtc.rtcClose(id);

    internal static byte rtcIsOpen(int id) => Native.Rtc.rtcIsOpen(id);

    internal static byte rtcIsClosed(int id) => Native.Rtc.rtcIsClosed(id);

    internal static int rtcMaxMessageSize(int id) => Native.Rtc.rtcMaxMessageSize(id);

    internal static int rtcGetBufferedAmount(int id) => Native.Rtc.rtcGetBufferedAmount(id);

    internal static int rtcSetBufferedAmountLowThreshold(int id, int amount) => Native.Rtc.rtcSetBufferedAmountLowThreshold(id, amount);

    internal static int rtcSetBufferedAmountLowCallback(int id, delegate* unmanaged[Cdecl]<int, void*, void> cb)
        => Native.Rtc.rtcSetBufferedAmountLowCallback(id, cb);

    internal static int rtcCreateDataChannelEx(int pc, sbyte* label, NativeDataChannelInit* init)
        => Native.Rtc.rtcCreateDataChannelEx(pc, label, (Native.rtcDataChannelInit*)init);

    internal static int rtcDeleteDataChannel(int dc) => Native.Rtc.rtcDeleteDataChannel(dc);

    internal static int rtcGetDataChannelStream(int dc) => Native.Rtc.rtcGetDataChannelStream(dc);

    internal static int rtcGetDataChannelLabel(int dc, sbyte* buffer, int size) => Native.Rtc.rtcGetDataChannelLabel(dc, buffer, size);

    internal static int rtcGetDataChannelProtocol(int dc, sbyte* buffer, int size) => Native.Rtc.rtcGetDataChannelProtocol(dc, buffer, size);

    internal static int rtcGetDataChannelReliability(int dc, NativeReliability* reliability)
        => Native.Rtc.rtcGetDataChannelReliability(dc, (Native.rtcReliability*)reliability);
}
