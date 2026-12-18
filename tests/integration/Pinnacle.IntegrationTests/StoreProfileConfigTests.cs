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

using System.Text.Json;
using Npgsql;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class StoreProfileConfigTests
{
    private static async Task<(string MaintConn, string DbName, string DbConn)> CreateIsolatedDbAsync(string prefix)
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");
        var dbName = $"pinnacle_{prefix}_{Guid.NewGuid():N}"[..28];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = dbName };

        await using (var conn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        return (maintCsb.ConnectionString, dbName, dbCsb.ConnectionString);
    }

    private static async Task DropDbAsync(string maintConn, string dbName)
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(maintConn);
        await conn.OpenAsync();
        await using (var term = new NpgsqlCommand(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
            conn))
        {
            term.Parameters.AddWithValue("db", dbName);
            await term.ExecuteNonQueryAsync();
        }
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", conn);
        await drop.ExecuteNonQueryAsync();
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Pinnacle.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Pinnacle.sln");
    }

    [Fact]
    public void All_Eleven_Presets_Match_LayerB_Behavioral_Matrix_And_Validation()
    {
        Assert.Equal(11, StoreProfilePresetCatalog.All.Count);
        Assert.Equal(11, BusinessProfiles.All.Count);

        var full = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.FullDining).Defaults;
        Assert.Equal(DeploymentModes.StoreHubLan, full.DeploymentMode);
        Assert.Equal(BillingFlows.PayLater, full.BillingFlow);
        Assert.Equal(KotTriggers.WaiterConfirm, full.KotTrigger);
        Assert.Equal(StoreUiLayouts.TableFloor, full.UiLayout);
        Assert.Equal(ReceiptPolicies.AlwaysPrint, full.ReceiptPolicy);

        var cafe = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.Cafe).Defaults;
        Assert.Equal(BillingFlows.Hybrid, cafe.BillingFlow);
        Assert.Equal(KotTriggers.AutoOnPaid, cafe.KotTrigger);
        Assert.Equal(StoreUiLayouts.CounterToken, cafe.UiLayout);
        Assert.True(cafe.TokenDisplayEnabled);
        Assert.True(cafe.MealSubscriptionsEnabled);

        var bakery = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.Bakery).Defaults;
        Assert.Equal(BillingFlows.PayFirst, bakery.BillingFlow);
        Assert.Equal(KotTriggers.None, bakery.KotTrigger);
        Assert.True(bakery.WeighingScaleEnabled);
        Assert.True(bakery.BarcodeScanEnabled);
        Assert.True(bakery.PreordersEnabled);

        var tea = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.TeaShop).Defaults;
        Assert.Equal(StoreUiLayouts.ExpressOneTap, tea.UiLayout);
        Assert.Equal(ReceiptPolicies.OnDemand, tea.ReceiptPolicy);

        var cloud = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.CloudKitchen).Defaults;
        Assert.Equal(KotTriggers.AutoOnOrder, cloud.KotTrigger);
        Assert.Equal(StoreUiLayouts.DispatchOnly, cloud.UiLayout);
        Assert.True(cloud.MultiBrandEnabled);

        var bar = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.BarLounge).Defaults;
        Assert.Equal(BillingFlows.PayLater, bar.BillingFlow);
        Assert.Equal(StoreUiLayouts.TableFloor, bar.UiLayout);
        Assert.True(bar.OpenTabsEnabled);
        Assert.True(bar.LiquorMlInventoryEnabled);

        var fc = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.FoodCourt).Defaults;
        Assert.True(fc.TokenDisplayEnabled);
        Assert.True(fc.VendorSplitEnabled);

        var dessert = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.DessertBar).Defaults;
        Assert.True(dessert.WeighingScaleEnabled);
        Assert.True(dessert.TokenDisplayEnabled);

        var catering = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.CateringMess).Defaults;
        Assert.Equal(BillingFlows.Hybrid, catering.BillingFlow);
        Assert.Equal(KotTriggers.AutoOnOrder, catering.KotTrigger);
        Assert.True(catering.PreordersEnabled);
        Assert.True(catering.MealSubscriptionsEnabled);

        var micro = StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.MicroAndroid).Defaults;
        Assert.Equal(DeploymentModes.StandaloneMobile, micro.DeploymentMode);
        Assert.Equal(BillingFlows.PayFirst, micro.BillingFlow);
        Assert.Equal(KotTriggers.None, micro.KotTrigger);
        Assert.Equal(StoreUiLayouts.ExpressOneTap, micro.UiLayout);

        Assert.Equal(BusinessProfiles.FullDining, StoreProfilePresetCatalog.FromLegacyPosProfile("FULL_DINE_IN_TABLE"));
        Assert.Throws<ArgumentException>(() => StoreProfilePresetCatalog.NormalizeAndValidate(full with { BusinessProfile = "INVALID_VERTICAL" }));
    }

    [Fact]
    public async Task LocalHub_StoreProfileConfig_Migrates_Audits_Immutably_And_Enforces_Monotonic_Version()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("spc_loc");
        try
        {
            await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(
                dbConn, Path.Combine(LocateRepoRoot(), "src", "local-hub", "Pinnacle.Data", "Migrations"));

            var svc = new StoreProfileConfigService(dbConn);
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var adminUser = UuidV7.NewGuid();
            var deviceId = UuidV7.NewGuid();
            var now = DateTimeOffset.UtcNow;

            var initial = await svc.GetOrInitializeAsync(tenantId, outletId);
            Assert.Equal(BusinessProfiles.FullDining, initial.BusinessProfile);
            Assert.Equal(DeploymentModes.StoreHubLan, initial.DeploymentMode);
            Assert.Equal(1, initial.ConfigVersion);

            var v2 = await svc.UpdateConfigAsync(new UpdateStoreProfileFlagsRequest(
                tenantId, outletId, adminUser, deviceId, now,
                "Switch outlet to Bar & Lounge vertical",
                BusinessProfile: BusinessProfiles.BarLounge,
                ApplyPresetDefaults: true));
            Assert.Equal(2, v2.ConfigVersion);
            Assert.True(v2.OpenTabsEnabled);
            Assert.True(v2.LiquorMlInventoryEnabled);

            var v3 = await svc.UpdateConfigAsync(new UpdateStoreProfileFlagsRequest(
                tenantId, outletId, adminUser, deviceId, now.AddSeconds(5),
                "Enable scale on bar kitchen platter station",
                WeighingScaleEnabled: true));
            Assert.Equal(3, v3.ConfigVersion);
            Assert.Equal(BusinessProfiles.BarLounge, v3.BusinessProfile);
            Assert.True(v3.WeighingScaleEnabled);
            Assert.True(v3.OpenTabsEnabled);

            // Stale cloud version <= 3 must be ignored cleanly
            var staleIgnored = await svc.UpsertSyncedFromCloudAsync(tenantId, outletId, StoreProfilePresetCatalog.DefaultFullDining with { ConfigVersion = 2 });
            Assert.Equal(3, staleIgnored.ConfigVersion);
            Assert.Equal(BusinessProfiles.BarLounge, staleIgnored.BusinessProfile);

            var newerSynced = await svc.UpsertSyncedFromCloudAsync(tenantId, outletId, StoreProfilePresetCatalog.GetPresetOrDefault(BusinessProfiles.Bakery).Defaults with { ConfigVersion = 4 });
            Assert.Equal(4, newerSynced.ConfigVersion);
            Assert.Equal(BusinessProfiles.Bakery, newerSynced.BusinessProfile);

            var logs = await svc.ListAuditLogsAsync(outletId);
            Assert.Equal(2, logs.Count);
            using var beforeDoc = JsonDocument.Parse(logs[1].BeforeJson);
            using var afterDoc = JsonDocument.Parse(logs[1].AfterJson);
            Assert.Equal("FULL_DINING", beforeDoc.RootElement.GetProperty("businessProfile").GetString());
            Assert.Equal("BAR_LOUNGE", afterDoc.RootElement.GetProperty("businessProfile").GetString());

            // Immutable trigger on store_profile_audit_logs
            await using var conn = new NpgsqlConnection(dbConn);
            await conn.OpenAsync();
            await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var mut = new NpgsqlCommand("DELETE FROM public.store_profile_audit_logs;", conn);
                await mut.ExecuteNonQueryAsync();
            });
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }

    [Fact]
    public async Task ControlPlane_Migration006_Backfills_Existing_Outlets_And_Enforces_Tenant_Rls()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("spc_cp");
        try
        {
            var cpMigrationsDir = Path.Combine(LocateRepoRoot(), "src", "cloud", "Pinnacle.ControlPlane", "Migrations");
            var sqlFiles = Directory.GetFiles(cpMigrationsDir, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();

            await using var adminConn = new NpgsqlConnection(dbConn);
            await adminConn.OpenAsync();
            // Apply migrations 001..005 first, insert a legacy outlet, THEN apply 006+ to prove safe backfill!
            foreach (var f in sqlFiles.Where(p => string.CompareOrdinal(Path.GetFileName(p), "006_") < 0))
            {
                await using var cmd = new NpgsqlCommand(await File.ReadAllTextAsync(f), adminConn);
                await cmd.ExecuteNonQueryAsync();
            }

            var tenantA = UuidV7.NewGuid();
            var tenantB = UuidV7.NewGuid();
            var outletA = UuidV7.NewGuid();
            var outletB = UuidV7.NewGuid();

            await using (var seed = new NpgsqlCommand(
                """
                INSERT INTO public.tenants (tenant_id, legal_name, brand_name, country_code, state_or_region, jurisdiction_pack_id, compliance_accepted_at_utc)
                VALUES (@ta, 'Legacy Dining A', 'Brand A', 'IN', 'KA', 'IN-GST-DPDP', NOW()),
                       (@tb, 'Legacy Dining B', 'Brand B', 'IN', 'MH', 'IN-GST-DPDP', NOW());
                INSERT INTO public.outlets (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id)
                VALUES (@oa, @ta, 'OUT-A', 'Outlet A', 'IN', 'KA', 'IN-GST-DPDP'),
                       (@ob, @tb, 'OUT-B', 'Outlet B', 'IN', 'MH', 'IN-GST-DPDP');
                """,
                adminConn))
            {
                seed.Parameters.AddWithValue("ta", tenantA);
                seed.Parameters.AddWithValue("tb", tenantB);
                seed.Parameters.AddWithValue("oa", outletA);
                seed.Parameters.AddWithValue("ob", outletB);
                await seed.ExecuteNonQueryAsync();
            }

            // Now apply 006_StoreProfileConfig.sql (and subsequent migrations 007+)
            foreach (var postFile in sqlFiles.Where(p => string.CompareOrdinal(Path.GetFileName(p), "006_") >= 0))
            {
                await using var mCmd = new NpgsqlCommand(await File.ReadAllTextAsync(postFile), adminConn);
                await mCmd.ExecuteNonQueryAsync();
            }

            // Verify backfill under strict non-superuser RLS runtime role
            var appConnTemplate = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN");
            var queryCs = string.IsNullOrWhiteSpace(appConnTemplate)
                ? dbConn
                : new NpgsqlConnectionStringBuilder(appConnTemplate) { Database = dbName }.ConnectionString;

            await using var runtimeConn = new NpgsqlConnection(queryCs);
            await runtimeConn.OpenAsync();
            await using var tx = await runtimeConn.BeginTransactionAsync();
            await using (var setTenant = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", runtimeConn, tx))
            {
                setTenant.Parameters.AddWithValue("tid", tenantA.ToString("D"));
                await setTenant.ExecuteNonQueryAsync();
            }

            var visibleCount = 0;
            string? bp = null;
            string? dm = null;
            await using (var chk = new NpgsqlCommand("SELECT outlet_id, business_profile, deployment_mode FROM public.store_profile_config;", runtimeConn, tx))
            await using (var r = await chk.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    visibleCount++;
                    Assert.Equal(outletA, r.GetGuid(0));
                    bp = r.GetString(1);
                    dm = r.GetString(2);
                }
            }

            Assert.Equal(1, visibleCount);
            Assert.Equal(BusinessProfiles.FullDining, bp);
            Assert.Equal(DeploymentModes.StoreHubLan, dm);
            await tx.CommitAsync();
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
