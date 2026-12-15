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
using Pinnacle.Data.Commissary;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class CommissaryFranchiseAndReservationsTests
{
    [Fact]
    public async Task Step5_2_CommissaryIndentDispatchVariance_And_ReservationVipAllergyKotFlag_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_comm_{Guid.NewGuid():N}"[..27];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = testDb };

        await using (var mConn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDb}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var svc = new CommissaryAndFranchiseService(dbCsb.ConnectionString);
            await svc.ApplyCommissaryMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var commissaryId = Guid.NewGuid();
            var actorId = Guid.NewGuid();

            // 1. Central Kitchen Indent -> Batch -> Dispatch (100 kg) -> Receipt (94.5 kg -> -5.5 variance)
            var indentId = await svc.SubmitIndentAsync(outletId, commissaryId, "Marinated Tikka Base", 100.000m);
            var batchId = await svc.RecordBatchProductionAsync(indentId, commissaryId, 100.000m, 18000);
            var dispatchId = await svc.DispatchBatchAsync(indentId, batchId, 100.000m);
            var recon = await svc.ReceiveAndReconcileDispatchAsync(tenantId, actorId, indentId, dispatchId, 94.500m);

            Assert.Equal(100.000m, recon.DispatchedQty);
            Assert.Equal(94.500m, recon.ReceivedQty);
            Assert.Equal(-5.500m, recon.VarianceQty);
            Assert.Equal("RECEIVED_WITH_VARIANCE", recon.ReconStatus);

            // 2. Reservation + Waitlist + VIP/Allergy safety KOT banner propagation
            var waitId = await svc.CreateReservationOrWaitlistAsync(
                outletId, "A. Kapoor (***42)", 4, DateTimeOffset.UtcNow.AddHours(1), isWaitlist: true, "VIP_GOLD", "PEANUT_ALLERGY_SEVERE");
            var kotAlert = await svc.SeatGuestAndBuildKotAlertAsync(waitId);

            Assert.Equal("SEATED", kotAlert.Status);
            Assert.Contains("VIP_GOLD", kotAlert.KotSafetyBanner);
            Assert.Contains("PEANUT_ALLERGY_SEVERE", kotAlert.KotSafetyBanner);
        }
        finally
        {
            await using var mConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await mConn.OpenAsync();
            await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDb}';", mConn);
            await term.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDb}\";", mConn);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
