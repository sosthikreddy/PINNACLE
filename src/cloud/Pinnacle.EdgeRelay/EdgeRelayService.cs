/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

using System.Collections.Concurrent;
using System.Security.Cryptography;
using Pinnacle.Domain.Enums;

namespace Pinnacle.EdgeRelay;

public sealed record EdgeRelayEnqueueResult(bool Accepted, int HttpStatus, string Code, Guid? EnvelopeId);

public sealed record EdgeRelayForwardResult(Guid EnvelopeId, bool Delivered, byte[] EphemeralCiphertext);

/// <summary>
/// Step 4.1 Opt-In Zero-Persistence Cellular EdgeRelay.
/// Strictly disabled in Mode A, stores zero disk/DB data, and cryptographically zeroes in-flight payload buffers upon Hub ACK.
/// </summary>
public sealed class ZeroRetentionEdgeRelayService
{
    private readonly ConcurrentDictionary<Guid, bool> _outletOptInFlags = new();
    private readonly ConcurrentDictionary<Guid, byte[]> _ephemeralInFlight = new();

    public void ConfigureOutletMode(Guid outletId, DataBoundaryMode tier, bool optInEdgeRelayForGuests)
    {
        // Rule: Mode A (LocalOnly) NEVER allows cloud relay payloads
        _outletOptInFlags[outletId] = tier != DataBoundaryMode.ModeA_StrictLocalOnly && optInEdgeRelayForGuests;
    }

    public EdgeRelayEnqueueResult SubmitEncryptedGuestEnvelope(Guid outletId, ReadOnlySpan<byte> e2eEncryptedPayload)
    {
        if (!_outletOptInFlags.TryGetValue(outletId, out var enabled) || !enabled)
        {
            return new EdgeRelayEnqueueResult(false, 403, "EDGE_RELAY_DISABLED_IN_MODE_A", null);
        }

        var id = Guid.NewGuid();
        _ephemeralInFlight[id] = e2eEncryptedPayload.ToArray();
        return new EdgeRelayEnqueueResult(true, 202, "RELAY_QUEUED_EPHEMERAL", id);
    }

    public EdgeRelayForwardResult? PopForLocalHubDelivery(Guid envelopeId)
    {
        if (!_ephemeralInFlight.TryGetValue(envelopeId, out var bytes))
        {
            return null;
        }
        return new EdgeRelayForwardResult(envelopeId, true, bytes.ToArray());
    }

    public bool AcknowledgeAndPurgeEnvelope(Guid envelopeId)
    {
        if (_ephemeralInFlight.TryRemove(envelopeId, out var removed))
        {
            CryptographicOperations.ZeroMemory(removed);
            return true;
        }
        return false;
    }

    public int GetRetainedPayloadCount() => _ephemeralInFlight.Count;
}
