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

using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Commissary;

public enum FranchiseGovernanceMode
{
    CORPORATE_LOCKED = 1,
    PRICE_FLEXIBLE = 2,
    OUTLET_LOCAL = 3
}

public sealed record CommissaryReceiptReconciliation(
    Guid ReceiptId,
    decimal DispatchedQty,
    decimal ReceivedQty,
    decimal VarianceQty,
    string ReconStatus);

public sealed record FranchiseEditOutcome(
    bool Succeeded,
    int HttpStatus,
    string Code,
    string? ResultingName,
    long? ResultingPriceMinor,
    string Reason);

public sealed record ReservationKotAlert(
    Guid ReservationId,
    string Status,
    string? KotSafetyBanner);

/// <summary>
/// Step 5.2 Commissary Central Kitchen Workflow, Franchise Governance Locks &amp; Reservations/VIP/Allergy KOT Alerting.
/// </summary>
public sealed class CommissaryAndFranchiseService
{
    private readonly string _connectionString;

    public CommissaryAndFranchiseService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyCommissaryMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in new[] { "001_OutletCoreSchema.sql", "014_CommissaryAndReservations.sql" })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<Guid> SubmitIndentAsync(
        Guid requestingOutletId,
        Guid commissaryOutletId,
        string itemName,
        decimal requestedQty,
        CancellationToken ct = default)
    {
        var id = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.commissary_indents (
                indent_id, requesting_outlet_id, commissary_outlet_id, item_name, requested_qty, status)
            VALUES (@id, @req, @comm, @item, @qty, 'SUBMITTED');
            """,
            conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("req", requestingOutletId);
        cmd.Parameters.AddWithValue("comm", commissaryOutletId);
        cmd.Parameters.AddWithValue("item", itemName);
        cmd.Parameters.AddWithValue("qty", requestedQty);
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task<Guid> RecordBatchProductionAsync(
        Guid indentId,
        Guid commissaryOutletId,
        decimal producedQty,
        long unitTransferCostMinor,
        CancellationToken ct = default)
    {
        var batchId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.commissary_production_batches (
                batch_id, indent_id, commissary_outlet_id, produced_qty, unit_transfer_cost_minor)
            VALUES (@bid, @iid, @comm, @qty, @cost);
            UPDATE public.commissary_indents SET status = 'IN_PRODUCTION' WHERE indent_id = @iid;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("bid", batchId);
            cmd.Parameters.AddWithValue("iid", indentId);
            cmd.Parameters.AddWithValue("comm", commissaryOutletId);
            cmd.Parameters.AddWithValue("qty", producedQty);
            cmd.Parameters.AddWithValue("cost", unitTransferCostMinor);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return batchId;
    }

    public async Task<Guid> DispatchBatchAsync(Guid indentId, Guid batchId, decimal dispatchedQty, CancellationToken ct = default)
    {
        var dispatchId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.commissary_dispatches (dispatch_id, indent_id, batch_id, dispatched_qty)
            VALUES (@did, @iid, @bid, @qty);
            UPDATE public.commissary_indents SET status = 'DISPATCHED' WHERE indent_id = @iid;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("did", dispatchId);
            cmd.Parameters.AddWithValue("iid", indentId);
            cmd.Parameters.AddWithValue("bid", batchId);
            cmd.Parameters.AddWithValue("qty", dispatchedQty);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return dispatchId;
    }

    public async Task<CommissaryReceiptReconciliation> ReceiveAndReconcileDispatchAsync(
        Guid tenantId,
        Guid actorUserId,
        Guid indentId,
        Guid dispatchId,
        decimal receivedQty,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        decimal dispatchedQty;
        Guid reqOutletId;
        await using (var qCmd = new NpgsqlCommand(
            """
            SELECT d.dispatched_qty, i.requesting_outlet_id
            FROM public.commissary_dispatches d
            JOIN public.commissary_indents i ON i.indent_id = d.indent_id
            WHERE d.dispatch_id = @did AND d.indent_id = @iid;
            """,
            conn,
            tx))
        {
            qCmd.Parameters.AddWithValue("did", dispatchId);
            qCmd.Parameters.AddWithValue("iid", indentId);
            await using var r = await qCmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            dispatchedQty = r.GetDecimal(0);
            reqOutletId = r.GetGuid(1);
        }

        decimal variance = receivedQty - dispatchedQty;
        var reconStatus = variance == 0m ? "RECEIVED_MATCHED" : "RECEIVED_WITH_VARIANCE";
        var receiptId = UuidV7.NewGuid();

        await using (var insCmd = new NpgsqlCommand(
            """
            INSERT INTO public.commissary_receipts (receipt_id, indent_id, dispatch_id, received_qty, variance_qty, recon_status)
            VALUES (@rid, @iid, @did, @rec, @var, @st);
            UPDATE public.commissary_indents SET status = @st WHERE indent_id = @iid;
            """,
            conn,
            tx))
        {
            insCmd.Parameters.AddWithValue("rid", receiptId);
            insCmd.Parameters.AddWithValue("iid", indentId);
            insCmd.Parameters.AddWithValue("did", dispatchId);
            insCmd.Parameters.AddWithValue("rec", receivedQty);
            insCmd.Parameters.AddWithValue("var", variance);
            insCmd.Parameters.AddWithValue("st", reconStatus);
            await insCmd.ExecuteNonQueryAsync(ct);
        }

        if (variance != 0m)
        {
            await using var aCmd = new NpgsqlCommand(
                """
                INSERT INTO public.audit_events (
                    event_id, tenant_id, outlet_id, actor_user_id, actor_device_id,
                    action, resource_type, resource_id, details_json, occurred_at_utc)
                VALUES (@eid, @tid, @oid, @uid, @did, 'COMMISSARY_RECEIPT_VARIANCE', 'commissary_receipt', @rid, @det::jsonb, NOW());
                """,
                conn,
                tx);
            aCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aCmd.Parameters.AddWithValue("tid", tenantId);
            aCmd.Parameters.AddWithValue("oid", reqOutletId);
            aCmd.Parameters.AddWithValue("uid", actorUserId);
            aCmd.Parameters.AddWithValue("did", Guid.Empty);
            aCmd.Parameters.AddWithValue("rid", receiptId.ToString());
            aCmd.Parameters.AddWithValue("det", FormattableString.Invariant($"{{\"dispatched\":{dispatchedQty},\"received\":{receivedQty},\"variance\":{variance}}}"));
            await aCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new CommissaryReceiptReconciliation(receiptId, dispatchedQty, receivedQty, variance, reconStatus);
    }

    public async Task<Guid> RegisterGovernedCatalogItemAsync(
        AuthorizationSubject ownerActor,
        Guid outletId,
        string itemName,
        FranchiseGovernanceMode mode,
        long basePriceMinor,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(ownerActor, outletId, Permissions.CatalogWrite, utcNow, isCorporateLockedResource: mode == FranchiseGovernanceMode.CORPORATE_LOCKED);
        if (!rbac.Allowed)
        {
            throw new UnauthorizedAccessException(rbac.Message);
        }

        var itemId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.franchise_menu_governance (
                item_id, tenant_id, outlet_id, item_name, governance_mode, base_price_minor)
            VALUES (@id, @tid, @oid, @name, @mode, @price);
            """,
            conn);
        cmd.Parameters.AddWithValue("id", itemId);
        cmd.Parameters.AddWithValue("tid", ownerActor.TenantId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("name", itemName);
        cmd.Parameters.AddWithValue("mode", mode.ToString());
        cmd.Parameters.AddWithValue("price", basePriceMinor);
        await cmd.ExecuteNonQueryAsync(ct);
        return itemId;
    }

    public async Task<FranchiseEditOutcome> AttemptEditGovernedItemAsync(
        AuthorizationSubject actor,
        Guid outletId,
        Guid itemId,
        string? newName,
        long? newPriceMinor,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        string currentName;
        FranchiseGovernanceMode mode;
        long currentPrice;

        await using (var qCmd = new NpgsqlCommand(
            "SELECT item_name, governance_mode, base_price_minor FROM public.franchise_menu_governance WHERE item_id = @id AND outlet_id = @oid;",
            conn))
        {
            qCmd.Parameters.AddWithValue("id", itemId);
            qCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await qCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                return new FranchiseEditOutcome(false, 404, "ITEM_NOT_FOUND", null, null, "Catalog item not found.");
            }
            currentName = r.GetString(0);
            mode = Enum.Parse<FranchiseGovernanceMode>(r.GetString(1));
            currentPrice = r.GetInt64(2);
        }

        // Enforce Rule 5.2 via central RbacPolicyEngine
        var rbac = RbacPolicyEngine.Evaluate(
            actor,
            outletId,
            Permissions.CatalogWrite,
            utcNow,
            isCorporateLockedResource: mode == FranchiseGovernanceMode.CORPORATE_LOCKED);

        if (!rbac.Allowed)
        {
            return new FranchiseEditOutcome(false, 403, rbac.DenialCode ?? "CORPORATE_LOCKED_FORBIDDEN", currentName, currentPrice, rbac.Message ?? "Denied");
        }

        if (mode == FranchiseGovernanceMode.PRICE_FLEXIBLE &&
            actor.Role != StaffRole.Owner &&
            newName is not null &&
            !string.Equals(newName, currentName, StringComparison.Ordinal))
        {
            return new FranchiseEditOutcome(false, 403, "NAME_LOCKED_IN_PRICE_FLEXIBLE", currentName, currentPrice, "Managers may adjust local prices in PRICE_FLEXIBLE mode, but corporate item name/recipe stays locked.");
        }

        var updatedName = newName ?? currentName;
        var updatedPrice = newPriceMinor ?? currentPrice;
        await using var updCmd = new NpgsqlCommand(
            "UPDATE public.franchise_menu_governance SET item_name = @n, base_price_minor = @p, updated_at_utc = @now WHERE item_id = @id;",
            conn);
        updCmd.Parameters.AddWithValue("id", itemId);
        updCmd.Parameters.AddWithValue("n", updatedName);
        updCmd.Parameters.AddWithValue("p", updatedPrice);
        updCmd.Parameters.AddWithValue("now", utcNow);
        await updCmd.ExecuteNonQueryAsync(ct);

        return new FranchiseEditOutcome(true, 200, "UPDATED", updatedName, updatedPrice, "Governed catalog item updated cleanly.");
    }

    public async Task<Guid> CreateReservationOrWaitlistAsync(
        Guid outletId,
        string guestNameMasked,
        int partySize,
        DateTimeOffset reservedForUtc,
        bool isWaitlist,
        string? vipTier,
        string? dietaryAllergyFlags,
        CancellationToken ct = default)
    {
        var id = UuidV7.NewGuid();
        var status = isWaitlist ? "WAITLISTED" : "BOOKED";
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.guest_reservations (
                reservation_id, outlet_id, guest_name_masked, party_size, reserved_for_utc, status, vip_tier, dietary_allergy_flags)
            VALUES (@id, @oid, @name, @ps, @dt, @st, @vip, @allergy);
            """,
            conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("name", guestNameMasked);
        cmd.Parameters.AddWithValue("ps", partySize);
        cmd.Parameters.AddWithValue("dt", reservedForUtc);
        cmd.Parameters.AddWithValue("st", status);
        cmd.Parameters.AddWithValue("vip", vipTier is null ? DBNull.Value : vipTier);
        cmd.Parameters.AddWithValue("allergy", dietaryAllergyFlags is null ? DBNull.Value : dietaryAllergyFlags);
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task<ReservationKotAlert> SeatGuestAndBuildKotAlertAsync(Guid reservationId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        string? vip = null, allergy = null;
        await using (var qCmd = new NpgsqlCommand(
            "SELECT vip_tier, dietary_allergy_flags FROM public.guest_reservations WHERE reservation_id = @id;", conn))
        {
            qCmd.Parameters.AddWithValue("id", reservationId);
            await using var r = await qCmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            vip = r.IsDBNull(0) ? null : r.GetString(0);
            allergy = r.IsDBNull(1) ? null : r.GetString(1);
        }

        string? banner = (vip, allergy) switch
        {
            (not null, not null) => $"KOT PRIORITY [{vip}] | CRITICAL ALLERGY: {allergy}",
            (not null, null) => $"KOT PRIORITY [{vip}]",
            (null, not null) => $"KOT CRITICAL ALLERGY: {allergy}",
            _ => null
        };

        await using var updCmd = new NpgsqlCommand(
            "UPDATE public.guest_reservations SET status = 'SEATED', kot_banner_alert = @ban WHERE reservation_id = @id;",
            conn);
        updCmd.Parameters.AddWithValue("id", reservationId);
        updCmd.Parameters.AddWithValue("ban", banner is null ? DBNull.Value : banner);
        await updCmd.ExecuteNonQueryAsync(ct);

        return new ReservationKotAlert(reservationId, "SEATED", banner);
    }
}
