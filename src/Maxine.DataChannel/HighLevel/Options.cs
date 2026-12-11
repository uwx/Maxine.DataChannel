using System;

namespace Maxine.DataChannel;

/// <summary>
/// Options for creating a PeerConnection. Defaults mirror a zeroed native
/// rtcConfiguration: STUN-only discovery through IceServers (none by
/// default, meaning host candidates and any configured servers only),
/// automatic negotiation enabled, auto-generated ECDSA certificate, and
/// library-chosen MTU and message size limits.
/// </summary>
public sealed class PeerConnectionOptions
{
    /// <summary>
    /// ICE server URIs, each matching
    /// [("stun"|"turn"|"turns") (":"|"://")][username ":" password "@"]hostname[":" port]["?transport=" ("udp"|"tcp"|"tls")].
    /// The default scheme is STUN, default port 3478 (5349 over TLS).
    /// Percent-encode reserved characters in credentials (":" is "%3A",
    /// "@" is "%40"). Empty by default.
    /// </summary>
    public string[] IceServers { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Proxy server URI for TURN relaying, format
    /// [("http"|"socks5") (":"|"://")][username ":" password "@"]hostname[":" port],
    /// or null for no proxy. Ignored by the libjuice ICE backend.
    /// </summary>
    public string? ProxyServer { get; set; }

    /// <summary>
    /// Bind only to this local address, or null for any. libjuice only.
    /// </summary>
    public string? BindAddress { get; set; }

    /// <summary>Certificate type when no certificate files are given (ECDSA by default).</summary>
    public RtcCertificateType CertificateType { get; set; } = RtcCertificateType.Default;

    /// <summary>Path to a certificate PEM file, or null to auto-generate.</summary>
    public string? CertificatePemFile { get; set; }

    /// <summary>Path to the private key PEM file, or null to auto-generate.</summary>
    public string? KeyPemFile { get; set; }

    /// <summary>Password for the key file, or null.</summary>
    public string? KeyPemPass { get; set; }

    /// <summary>ICE transport policy (All by default, or Relay to force TURN relaying).</summary>
    public IceTransportPolicy IceTransportPolicy { get; set; } = IceTransportPolicy.All;

    /// <summary>Enable ICE over TCP.</summary>
    public bool EnableIceTcp { get; set; }

    /// <summary>
    /// Multiplex ICE so multiple components share one UDP port.
    /// libjuice only; combine with a local port range on Unix-like
    /// platforms.
    /// </summary>
    public bool EnableIceUdpMux { get; set; }
    /// <summary>
    /// When false (default), libdatachannel negotiates automatically:
    /// creating a data channel or setting a remote description triggers
    /// a local description via the LocalDescriptionReceived event. When
    /// true, the caller must drive negotiation explicitly through
    /// SetLocalDescriptionAsync after creating channels and after setting
    /// remote descriptions. Manual mode is required for renegotiation
    /// scenarios that need answers on demand.
    /// </summary>
    public bool DisableAutoNegotiation { get; set; }

    /// <summary>
    /// Allocate the SRTP media transport even when no tracks exist, as
    /// required to add media tracks during later renegotiation.
    /// </summary>
    public bool ForceMediaTransport { get; set; }

    /// <summary>First port of the allowed local port range, 0 for automatic.</summary>
    public ushort PortRangeBegin { get; set; }

    /// <summary>Last port of the allowed local port range, 0 for automatic.</summary>
    public ushort PortRangeEnd { get; set; }

    /// <summary>MTU in bytes, or 0 for automatic (1280 by default). Must not be negative.</summary>
    public int Mtu { get; set; }

    /// <summary>
    /// Local maximum message size for data channels, or 0 for the
    /// library default. Must not be negative.
    /// </summary>
    public int MaxMessageSize { get; set; }

    /// <summary>
    /// Skip DTLS fingerprint verification. Only appropriate for trusted
    /// private deployments; disables a security check.
    /// </summary>
    public bool DisableFingerprintVerification { get; set; }

    /// <summary>
    /// Buffered-amount-low threshold (bytes) applied to data channels
    /// created remotely on this connection. Locally created channels use
    /// their own DataChannelOptions threshold. Default 0.
    /// </summary>
    public int DataChannelBufferedAmountLowThreshold { get; set; }
}

/// <summary>
/// Reliability settings for a data channel, mirroring native
/// rtcReliability. Defaults are ordered and reliable. When Unreliable is
/// false, MaxPacketLifeTimeMs and MaxRetransmits are ignored by the
/// native layer and the wrapper validation rejects setting them. When
/// Unreliable is true and MaxPacketLifeTimeMs is non-zero, the channel
/// is partially reliable timed (retransmissions stop after the lifetime);
/// otherwise MaxRetransmits caps retransmission attempts (0 means send
/// once, best effort).
/// </summary>
public readonly struct DataChannelReliability
{
    /// <summary>Creates reliability settings.</summary>
    public DataChannelReliability(bool unordered = false, bool unreliable = false, uint maxPacketLifeTimeMs = 0, uint maxRetransmits = 0)
    {
        Unordered = unordered;
        Unreliable = unreliable;
        MaxPacketLifeTimeMs = maxPacketLifeTimeMs;
        MaxRetransmits = maxRetransmits;
    }

    /// <summary>True when messages may arrive out of order.</summary>
    public bool Unordered { get; }

    /// <summary>True for partial reliability (bounded lifetime or retransmits).</summary>
    public bool Unreliable { get; }

    /// <summary>Timed partial reliability window in milliseconds; 0 when unused.</summary>
    public uint MaxPacketLifeTimeMs { get; }

    /// <summary>Maximum retransmission attempts when timed mode is unused; 0 means no retransmission.</summary>
    public uint MaxRetransmits { get; }

    /// <summary>Ordered, fully reliable (the default). Returns a new instance each time.</summary>
    public static DataChannelReliability ReliableOrdered => new();

    /// <summary>Unordered, fully reliable.</summary>
    public static DataChannelReliability ReliableUnordered => new(unordered: true);

    /// <summary>Ordered, unreliable with a retransmission lifetime window.</summary>
    public static DataChannelReliability UnreliableOrdered(uint maxPacketLifeTimeMs) => new(unordered: false, unreliable: true, maxPacketLifeTimeMs: maxPacketLifeTimeMs);

    /// <summary>Unordered, unreliable with a retransmission lifetime window.</summary>
    public static DataChannelReliability UnreliableUnordered(uint maxPacketLifeTimeMs) => new(unordered: true, unreliable: true, maxPacketLifeTimeMs: maxPacketLifeTimeMs);

    /// <summary>Unordered best-effort: sent once, never retransmitted. Suitable for loss-tolerant game state.</summary>
    public static DataChannelReliability BestEffortUnordered => new(unordered: true, unreliable: true, maxPacketLifeTimeMs: 0, maxRetransmits: 0);
}

/// <summary>
/// Options for creating a local data channel. Defaults create an
/// ordered, reliable channel negotiated by the WebRTC layer with an
/// empty subprotocol and awaits full drain (threshold 0) before
/// SendAsync continues.
/// </summary>
public sealed class DataChannelOptions
{
    /// <summary>Reliability settings. Default ordered reliable.</summary>
    public DataChannelReliability Reliability { get; set; } = DataChannelReliability.ReliableOrdered;

    /// <summary>
    /// Subprotocol name (UTF-8, at most 255 bytes), or null for empty.
    /// </summary>
    public string? Protocol { get; set; }

    /// <summary>
    /// True when the channel is assumed negotiated out-of-band and must
    /// not be negotiated by the WebRTC layer. Both peers must create the
    /// channel with the same stream id in this mode.
    /// </summary>
    public bool Negotiated { get; set; }

    /// <summary>True to use Stream as the SCTP stream id instead of auto-selecting one.</summary>
    public bool ManualStream { get; set; }

    /// <summary>SCTP stream id (0 to 65534) used when ManualStream is true.</summary>
    public ushort Stream { get; set; }

    /// <summary>
    /// Buffered-amount-low threshold in bytes. The native layer raises
    /// the buffered-amount-low callback when the send buffer drains from
    /// above this value to at or below it; SendAsync waits for that
    /// drain point before handing more data to the native layer. Must
    /// not be negative. Default 0 (wait for a fully drained send buffer).
    /// </summary>
    public int BufferedAmountLowThreshold { get; set; }
}

internal static class OptionsValidation
{
    internal static void ValidatePeerConnectionOptions(PeerConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.IceServers is null)
            throw new ArgumentException("IceServers must not be null.", nameof(options));
        for (int i = 0; i < options.IceServers.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(options.IceServers[i]))
                throw new ArgumentException("ICE server entries must be non-empty strings.", nameof(options));
        }
        if (options.Mtu < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Mtu must not be negative.");
        if (options.MaxMessageSize < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxMessageSize must not be negative.");
        if (options.DataChannelBufferedAmountLowThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "DataChannelBufferedAmountLowThreshold must not be negative.");
    }
    internal static void ValidateDataChannelOptions(DataChannelOptions options, string label)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(label))
            throw new ArgumentException("Data channel label must be non-empty.", nameof(label));
        if (System.Text.Encoding.UTF8.GetByteCount(label) > 65535)
            throw new ArgumentException("Data channel label exceeds 65535 UTF-8 bytes.", nameof(label));
        if (options.Protocol is not null)
        {
            if (System.Text.Encoding.UTF8.GetByteCount(options.Protocol) > 255)
                throw new ArgumentException("Protocol exceeds 255 UTF-8 bytes.", nameof(options));
        }
        var r = options.Reliability;
        if (!r.Unreliable)
        {
            if (r.MaxPacketLifeTimeMs != 0 || r.MaxRetransmits != 0)
                throw new ArgumentException("MaxPacketLifeTimeMs and MaxRetransmits require Unreliable to be true.", nameof(options));
        }
        if (options.BufferedAmountLowThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "BufferedAmountLowThreshold must not be negative.");
        if (options.ManualStream)
        {
            if (options.Stream > 65534)
                throw new ArgumentOutOfRangeException(nameof(options), "Stream must be at most 65534.");
        }
    }
}
