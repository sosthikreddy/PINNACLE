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

using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Webhooks;

namespace Pinnacle.Data.Aggregators;

public sealed record NormalizedAggregatorLine(string ExternalSkuId, string ItemName, int Quantity, long UnitPriceMinor);

public sealed record NormalizedAggregatorOrder(
    string AggregatorId,
    string ExternalOrderId,
    string RiderPickupOtp,
    long GrossTotalMinor,
    IReadOnlyList<NormalizedAggregatorLine> Lines);

public sealed record AggregatorWebhookIngestOutcome(
    bool Accepted,
    int HttpStatusCode,
    string StatusCode,
    Guid? AggOrderId,
    bool IsQuarantinedForSkuMapping,
    IReadOnlyList<string> UnmappedSkus);

public sealed record PayoutReconciliationItem(
    string ExternalOrderId,
    long ExpectedNetMinor,
    long ReportedPayoutMinor,
    long DiscrepancyMinor,
    string Status);

public sealed record AggregatorSyncDispatch(string AggregatorId, Guid OutletId, string Action, string TargetId, DateTimeOffset DispatchedAtUtc);

public interface IAggregatorAdapter
{
    string AggregatorId { get; }
    bool UsesEd25519Signatures => false;
    NormalizedAggregatorOrder ParseWebhookOrder(string rawJsonPayload);
}

public sealed class ZomatoAdapter : IAggregatorAdapter
{
    public string AggregatorId => "ZOMATO";
    public NormalizedAggregatorOrder ParseWebhookOrder(string rawJsonPayload) =>
        JsonAggregatorParser.ParseStandard("ZOMATO", rawJsonPayload);
}

public sealed class SwiggyAdapter : IAggregatorAdapter
{
    public string AggregatorId => "SWIGGY";
    public NormalizedAggregatorOrder ParseWebhookOrder(string rawJsonPayload) =>
        JsonAggregatorParser.ParseStandard("SWIGGY", rawJsonPayload);
}

public sealed class OndcAdapter : IAggregatorAdapter
{
    public string AggregatorId => "ONDC";
    public bool UsesEd25519Signatures => true;
    public NormalizedAggregatorOrder ParseWebhookOrder(string rawJsonPayload) =>
        JsonAggregatorParser.ParseStandard("ONDC", rawJsonPayload);
}

public sealed class UberEatsAdapter : IAggregatorAdapter
{
    public string AggregatorId => "UBER_EATS";
    public NormalizedAggregatorOrder ParseWebhookOrder(string rawJsonPayload) =>
        JsonAggregatorParser.ParseStandard("UBER_EATS", rawJsonPayload);
}

public sealed class DoorDashAdapter : IAggregatorAdapter
{
    public string AggregatorId => "DOORDASH";
    public NormalizedAggregatorOrder ParseWebhookOrder(string rawJsonPayload) =>
        JsonAggregatorParser.ParseStandard("DOORDASH", rawJsonPayload);
}

internal static class JsonAggregatorParser
{
    public static NormalizedAggregatorOrder ParseStandard(string aggregatorId, string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        var extOrderId = root.GetProperty("external_order_id").GetString() ?? throw new FormatException("Missing external_order_id");
        var otp = root.TryGetProperty("pickup_otp", out var otpProp) ? otpProp.GetString() ?? "0000" : "0000";
        var gross = root.GetProperty("gross_total_minor").GetInt64();
        var lines = new List<NormalizedAggregatorLine>();
        foreach (var el in root.GetProperty("items").EnumerateArray())
        {
            lines.Add(new NormalizedAggregatorLine(
                el.GetProperty("external_sku_id").GetString()!,
                el.GetProperty("name").GetString()!,
                el.GetProperty("qty").GetInt32(),
                el.GetProperty("unit_price_minor").GetInt64()));
        }
        return new NormalizedAggregatorOrder(aggregatorId, extOrderId, otp, gross, lines);
    }
}

/// <summary>
/// Step 5.1 Opt-In Food Delivery Aggregator Gateway (Zomato, Swiggy, ONDC, UberEats, DoorDash).
/// Disabled in Mode A; never exports local CRM; quarantines unknown SKUs safely; reconciles settlement CSV payouts.
/// </summary>
public sealed class AggregatorGatewayService
{
    private readonly string _connectionString;
    private readonly Dictionary<string, IAggregatorAdapter> _adapters;
    private readonly List<AggregatorSyncDispatch> _outboundDispatches = new();

    public AggregatorGatewayService(string connectionString)
    {
        _connectionString = connectionString;
        _adapters = new Dictionary<string, IAggregatorAdapter>(StringComparer.OrdinalIgnoreCase)
        {
            ["ZOMATO"] = new ZomatoAdapter(),
            ["SWIGGY"] = new SwiggyAdapter(),
            ["ONDC"] = new OndcAdapter(),
            ["UBER_EATS"] = new UberEatsAdapter(),
            ["DOORDASH"] = new DoorDashAdapter()
        };
    }

    public IReadOnlyCollection<string> RegisteredAdapters => _adapters.Keys;
    public IReadOnlyList<AggregatorSyncDispatch> OutboundDispatches => _outboundDispatches;

    public async Task ApplyAggregatorMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in new[] { "001_OutletCoreSchema.sql", "002_MenuAndOrdersSchema.sql", "013_AggregatorsAndReconciliation.sql" })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<(bool Enabled, int HttpStatus, string Code)> ConfigureAggregatorAsync(
        Guid outletId,
        string aggregatorId,
        DataBoundaryMode dataBoundaryMode,
        bool enable,
        int commissionRateBps = 2200,
        CancellationToken ct = default)
    {
        if (dataBoundaryMode == DataBoundaryMode.ModeA_StrictLocalOnly && enable)
        {
            return (false, 403, "AGGREGATOR_DISABLED_IN_MODE_A");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.outlet_aggregator_settings (outlet_id, aggregator_id, is_enabled, commission_rate_bps)
            VALUES (@oid, @aid, @en, @bps)
            ON CONFLICT (outlet_id, aggregator_id) DO UPDATE
            SET is_enabled = EXCLUDED.is_enabled, commission_rate_bps = EXCLUDED.commission_rate_bps, updated_at_utc = NOW();
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("aid", aggregatorId.ToUpperInvariant());
        cmd.Parameters.AddWithValue("en", enable);
        cmd.Parameters.AddWithValue("bps", commissionRateBps);
        await cmd.ExecuteNonQueryAsync(ct);
        return (true, 200, "AGGREGATOR_CONFIGURED");
    }

    public async Task MapExternalSkuAsync(Guid outletId, string aggregatorId, string externalSkuId, Guid menuItemId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.aggregator_sku_mappings (outlet_id, aggregator_id, external_sku_id, internal_menu_item_id)
            VALUES (@oid, @aid, @ext, @mid)
            ON CONFLICT (outlet_id, aggregator_id, external_sku_id) DO UPDATE
            SET internal_menu_item_id = EXCLUDED.internal_menu_item_id;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("aid", aggregatorId.ToUpperInvariant());
        cmd.Parameters.AddWithValue("ext", externalSkuId);
        cmd.Parameters.AddWithValue("mid", menuItemId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AggregatorWebhookIngestOutcome> IngestSignedOrderWebhookAsync(
        Guid outletId,
        string aggregatorId,
        DataBoundaryMode dataBoundaryMode,
        string deliveryId,
        byte[] rawBodyBytes,
        string? signatureHeader,
        byte[] secretOrEd25519PublicKey,
        long? ed25519TimestampUnix,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (dataBoundaryMode == DataBoundaryMode.ModeA_StrictLocalOnly)
        {
            return new AggregatorWebhookIngestOutcome(false, 403, "AGGREGATOR_DISABLED_IN_MODE_A", null, false, Array.Empty<string>());
        }

        if (!_adapters.TryGetValue(aggregatorId, out var adapter))
        {
            return new AggregatorWebhookIngestOutcome(false, 400, "UNKNOWN_AGGREGATOR", null, false, Array.Empty<string>());
        }

        WebhookValidationOutcome auth = adapter.UsesEd25519Signatures
            ? WebhookSignatureValidator.VerifyEd25519(secretOrEd25519PublicKey, ed25519TimestampUnix ?? 0, signatureHeader, rawBodyBytes, utcNow)
            : WebhookSignatureValidator.VerifyHmacSha256(secretOrEd25519PublicKey, signatureHeader, rawBodyBytes, utcNow);

        if (!auth.Valid)
        {
            return new AggregatorWebhookIngestOutcome(false, auth.HttpStatusCode, auth.ErrorCode, null, false, Array.Empty<string>());
        }

        var rawJson = Encoding.UTF8.GetString(rawBodyBytes);
        var normalized = adapter.ParseWebhookOrder(rawJson);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Verify aggregator opt-in enabled & check commission rate
        int commissionBps = 2200;
        await using (var sCmd = new NpgsqlCommand(
            "SELECT is_enabled, commission_rate_bps FROM public.outlet_aggregator_settings WHERE outlet_id = @oid AND aggregator_id = @aid;",
            conn,
            tx))
        {
            sCmd.Parameters.AddWithValue("oid", outletId);
            sCmd.Parameters.AddWithValue("aid", adapter.AggregatorId);
            await using var r = await sCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct) || !r.GetBoolean(0))
            {
                await tx.RollbackAsync(ct);
                return new AggregatorWebhookIngestOutcome(false, 403, "AGGREGATOR_NOT_ENABLED", null, false, Array.Empty<string>());
            }
            commissionBps = r.GetInt32(1);
        }

        // Strict replay guard (409 Conflict)
        await using (var repCmd = new NpgsqlCommand(
            """
            INSERT INTO public.aggregator_webhook_replay_guard (aggregator_id, delivery_id, payload_sha256)
            VALUES (@aid, @did, @sha)
            ON CONFLICT (aggregator_id, delivery_id) DO NOTHING;
            """,
            conn,
            tx))
        {
            repCmd.Parameters.AddWithValue("aid", adapter.AggregatorId);
            repCmd.Parameters.AddWithValue("did", deliveryId);
            repCmd.Parameters.AddWithValue("sha", auth.PayloadSha256Hex);
            if (await repCmd.ExecuteNonQueryAsync(ct) == 0)
            {
                await tx.RollbackAsync(ct);
                return new AggregatorWebhookIngestOutcome(false, 409, "DUPLICATE_WEBHOOK_REPLAY", null, false, Array.Empty<string>());
            }
        }

        // Check SKU mappings; quarantine unknown SKUs into NEEDS_SKU_MAPPING instead of dropping paid orders!
        var mappedSkus = new HashSet<string>(StringComparer.Ordinal);
        await using (var mCmd = new NpgsqlCommand(
            "SELECT external_sku_id FROM public.aggregator_sku_mappings WHERE outlet_id = @oid AND aggregator_id = @aid;",
            conn,
            tx))
        {
            mCmd.Parameters.AddWithValue("oid", outletId);
            mCmd.Parameters.AddWithValue("aid", adapter.AggregatorId);
            await using var mr = await mCmd.ExecuteReaderAsync(ct);
            while (await mr.ReadAsync(ct)) mappedSkus.Add(mr.GetString(0));
        }

        var unmapped = normalized.Lines.Select(l => l.ExternalSkuId).Where(s => !mappedSkus.Contains(s)).Distinct().ToList();
        var status = unmapped.Count > 0 ? "NEEDS_SKU_MAPPING" : "ACCEPTED_INTO_POS";
        long expectedCommission = checked(normalized.GrossTotalMinor * commissionBps) / 10_000L;
        long expectedNet = normalized.GrossTotalMinor - expectedCommission;
        var aggOrderId = UuidV7.NewGuid();

        await using (var insCmd = new NpgsqlCommand(
            """
            INSERT INTO public.aggregator_orders (
                agg_order_id, outlet_id, aggregator_id, external_order_id, status,
                rider_pickup_otp, gross_total_minor, expected_commission_minor, expected_net_payout_minor, raw_payload_json)
            VALUES (@id, @oid, @aid, @ext, @st, @otp, @gross, @comm, @net, @raw::jsonb);
            """,
            conn,
            tx))
        {
            insCmd.Parameters.AddWithValue("id", aggOrderId);
            insCmd.Parameters.AddWithValue("oid", outletId);
            insCmd.Parameters.AddWithValue("aid", adapter.AggregatorId);
            insCmd.Parameters.AddWithValue("ext", normalized.ExternalOrderId);
            insCmd.Parameters.AddWithValue("st", status);
            insCmd.Parameters.AddWithValue("otp", normalized.RiderPickupOtp);
            insCmd.Parameters.AddWithValue("gross", normalized.GrossTotalMinor);
            insCmd.Parameters.AddWithValue("comm", expectedCommission);
            insCmd.Parameters.AddWithValue("net", expectedNet);
            insCmd.Parameters.AddWithValue("raw", rawJson);
            await insCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new AggregatorWebhookIngestOutcome(true, 200, status, aggOrderId, unmapped.Count > 0, unmapped);
    }

    public async Task<bool> ResolveQuarantinedOrderAsync(Guid aggOrderId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.aggregator_orders SET status = 'ACCEPTED_INTO_POS' WHERE agg_order_id = @id AND status = 'NEEDS_SKU_MAPPING';",
            conn);
        cmd.Parameters.AddWithValue("id", aggOrderId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<(bool Allowed, int HttpStatus, string Code)> ToggleBusyModeAsync(
        AuthorizationSubject actor,
        Guid outletId,
        string aggregatorId,
        bool busyEnabled,
        int durationMinutes,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.AggregatorBusyMode, utcNow);
        if (!rbac.Allowed)
        {
            return (false, 403, rbac.DenialCode ?? "BUSY_MODE_FORBIDDEN");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.outlet_aggregator_settings SET busy_mode_until_utc = @until WHERE outlet_id = @oid AND aggregator_id = @aid;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("aid", aggregatorId.ToUpperInvariant());
        cmd.Parameters.AddWithValue("until", busyEnabled ? utcNow.AddMinutes(durationMinutes) : DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);

        _outboundDispatches.Add(new AggregatorSyncDispatch(aggregatorId.ToUpperInvariant(), outletId, busyEnabled ? "BUSY_ON" : "BUSY_OFF", durationMinutes.ToString(CultureInfo.InvariantCulture), utcNow));
        return (true, 200, "OK");
    }

    public async Task<int> PushTwoWay86StatusAsync(Guid outletId, string itemIdOrSku, bool isAvailable, DateTimeOffset utcNow, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT aggregator_id FROM public.outlet_aggregator_settings WHERE outlet_id = @oid AND is_enabled = TRUE;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        var enabled = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) enabled.Add(r.GetString(0));

        foreach (var aid in enabled)
        {
            _outboundDispatches.Add(new AggregatorSyncDispatch(aid, outletId, isAvailable ? "UNMARK_86" : "MARK_86", itemIdOrSku, utcNow));
        }
        return enabled.Count;
    }

    public async Task<bool> VerifyRiderPickupOtpAsync(Guid outletId, string externalOrderId, string providedOtp, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT rider_pickup_otp FROM public.aggregator_orders WHERE outlet_id = @oid AND external_order_id = @ext;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("ext", externalOrderId);
        var actual = (await cmd.ExecuteScalarAsync(ct)) as string;
        return string.Equals(actual, providedOtp, StringComparison.Ordinal);
    }

    public async Task<IReadOnlyList<PayoutReconciliationItem>> ReconcileSettlementCsvAsync(
        Guid outletId,
        string aggregatorId,
        string csvContent,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var expectedByOrder = new Dictionary<string, long>(StringComparer.Ordinal);
        await using (var qCmd = new NpgsqlCommand(
            "SELECT external_order_id, expected_net_payout_minor FROM public.aggregator_orders WHERE outlet_id = @oid AND aggregator_id = @aid;",
            conn))
        {
            qCmd.Parameters.AddWithValue("oid", outletId);
            qCmd.Parameters.AddWithValue("aid", aggregatorId.ToUpperInvariant());
            await using var r = await qCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) expectedByOrder[r.GetString(0)] = r.GetInt64(1);
        }

        var results = new List<PayoutReconciliationItem>();
        foreach (var rawLine in csvContent.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith("external_order_id", StringComparison.OrdinalIgnoreCase)) continue;
            var cols = rawLine.Split(',');
            var extId = cols[0].Trim();
            long reportedNet = long.Parse(cols[3].Trim(), CultureInfo.InvariantCulture);

            string status;
            long expected = 0;
            long discrepancy;
            if (!expectedByOrder.TryGetValue(extId, out expected))
            {
                status = "MISSING_IN_POS";
                discrepancy = reportedNet;
            }
            else
            {
                discrepancy = reportedNet - expected;
                status = discrepancy == 0 ? "MATCHED" : (discrepancy < 0 ? "UNDERPAID_DISCREPANCY" : "OVERPAID_OR_ADJUSTMENT");
            }

            results.Add(new PayoutReconciliationItem(extId, expected, reportedNet, discrepancy, status));

            await using var insCmd = new NpgsqlCommand(
                """
                INSERT INTO public.aggregator_payout_reconciliations (
                    recon_id, outlet_id, aggregator_id, external_order_id, expected_net_minor, reported_payout_minor, discrepancy_minor, status)
                VALUES (@id, @oid, @aid, @ext, @exp, @rep, @disc, @st);
                """,
                conn);
            insCmd.Parameters.AddWithValue("id", UuidV7.NewGuid());
            insCmd.Parameters.AddWithValue("oid", outletId);
            insCmd.Parameters.AddWithValue("aid", aggregatorId.ToUpperInvariant());
            insCmd.Parameters.AddWithValue("ext", extId);
            insCmd.Parameters.AddWithValue("exp", expected);
            insCmd.Parameters.AddWithValue("rep", reportedNet);
            insCmd.Parameters.AddWithValue("disc", discrepancy);
            insCmd.Parameters.AddWithValue("st", status);
            await insCmd.ExecuteNonQueryAsync(ct);
        }

        return results;
    }
}
