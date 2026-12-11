using System;

namespace Maxine.DataChannel;

/// <summary>
/// An SDP session description exchanged with the remote peer over the
/// application's signaling channel. Type is one of "offer", "answer",
/// "pranswer", or "rollback" (rollback carries no SDP and is not
/// represented by this type; see PeerConnection.Rollback).
/// </summary>
/// <param name="Sdp">The SDP text.</param>
/// <param name="Type">The description type.</param>
public sealed record SessionDescription(string Sdp, string Type)
{
    /// <summary>Conventional type strings.</summary>
    public const string Offer = "offer";

    /// <summary>Conventional type strings.</summary>
    public const string Answer = "answer";

    /// <summary>Conventional type strings.</summary>
    public const string PrAnswer = "pranswer";

    /// <summary>Conventional type strings.</summary>
    public const string Rollback = "rollback";

    /// <summary>Returns true when Type is "offer".</summary>
    public bool IsOffer => string.Equals(Type, Offer, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns true when Type is "answer".</summary>
    public bool IsAnswer => string.Equals(Type, Answer, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One trickled ICE candidate. Candidate is the SDP candidate string
/// (without the "a=" prefix); Mid is the media section identifier it
/// belongs to, or null when libdatachannel will autodetect it.
/// </summary>
/// <param name="Candidate">The candidate SDP string.</param>
/// <param name="Mid">The media id, or null for autodetection.</param>
public sealed record IceCandidateInfo(string Candidate, string? Mid);
