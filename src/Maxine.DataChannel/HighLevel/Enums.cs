namespace Maxine.DataChannel;

/// <summary>
/// Peer connection state. Values mirror the C rtcState enum in libdatachannel v0.25.0.
/// </summary>
public enum PeerConnectionState
{
    New = 0,
    Connecting = 1,
    Connected = 2,
    Disconnected = 3,
    Failed = 4,
    Closed = 5,
}

/// <summary>
/// ICE connection state. Values mirror the C rtcIceState enum.
/// </summary>
public enum IceState
{
    New = 0,
    Checking = 1,
    Connected = 2,
    Completed = 3,
    Failed = 4,
    Disconnected = 5,
    Closed = 6,
}

/// <summary>
/// ICE gathering state. Values mirror the C rtcGatheringState enum.
/// </summary>
public enum IceGatheringState
{
    New = 0,
    InProgress = 1,
    Complete = 2,
}

/// <summary>
/// Signaling state. Values mirror the C rtcSignalingState enum.
/// </summary>
public enum SignalingState
{
    Stable = 0,
    HaveLocalOffer = 1,
    HaveRemoteOffer = 2,
    HaveLocalPrAnswer = 3,
    HaveRemotePrAnswer = 4,
}

/// <summary>
/// Log severity. Values mirror the C rtcLogLevel enum, which must match
/// the underlying plog severities. Passed to rtcInitLogger.
/// </summary>
public enum RtcLogLevel
{
    None = 0,
    Fatal = 1,
    Error = 2,
    Warning = 3,
    Info = 4,
    Debug = 5,
    Verbose = 6,
}

/// <summary>
/// Certificate type for the auto-generated DTLS certificate.
/// Values mirror the C rtcCertificateType enum.
/// </summary>
public enum RtcCertificateType
{
    Default = 0,
    Ecdsa = 1,
    Rsa = 2,
}

/// <summary>
/// ICE transport policy. Values mirror the C rtcTransportPolicy enum.
/// </summary>
public enum IceTransportPolicy
{
    All = 0,
    Relay = 1,
}
