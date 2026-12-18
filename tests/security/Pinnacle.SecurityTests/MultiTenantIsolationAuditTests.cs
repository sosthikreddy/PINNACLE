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

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class MultiTenantIsolationAuditTests : IAsyncLifetime
{
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string _adminBaseConn = string.Empty;
    private string _testDbName = string.Empty;
    private string _dbAdminConn = string.Empty;
    private string _dbAppConn = string.Empty;
    private string _runtimeUser = "pinnacle_app_runtime";
    private string _ec256Pem = string.Empty;
    private string _edPrivB64 = string.Empty;
    private string _edPubB64 = string.Empty;

    public async Task InitializeAsync()
    {
        _adminBaseConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN must be set.");
        var baseAppConn = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_APP_CONN must be set.");

        _testDbName = $"pinnacle_sec_rls_{Guid.NewGuid():N}"[..28];
        await using (var adm = new NpgsqlConnection(_adminBaseConn))
        {
            await adm.OpenAsync();
            await using var cr = new NpgsqlCommand($"CREATE DATABASE \"{_testDbName}\" TEMPLATE template0 ENCODING 'UTF8';", adm);
            await cr.ExecuteNonQueryAsync();
        }

        _dbAdminConn = new NpgsqlConnectionStringBuilder(_adminBaseConn) { Database = _testDbName }.ConnectionString;
        var appBld = new NpgsqlConnectionStringBuilder(baseAppConn) { Database = _testDbName };
        _runtimeUser = string.IsNullOrWhiteSpace(appBld.Username) ? "pinnacle_app_runtime" : appBld.Username;
        _dbAppConn = appBld.ConnectionString;

        using (var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            _ec256Pem = ecdsa.ExportPkcs8PrivateKeyPem();
        }

        var kp = Pinnacle.Security.Licensing.Ed25519LicenseAuthority.GenerateKeyPair();
        _edPrivB64 = Convert.ToBase64String(kp.PrivateKey32);
        _edPubB64 = Convert.ToBase64String(kp.PublicKey32);

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("PINNACLE_PG_ADMIN_CONN", _dbAdminConn);
            b.UseSetting("PINNACLE_PG_APP_CONN", _dbAppConn);
            b.UseSetting("PINNACLE_CONTROLPLANE_JWT_PEM", _ec256Pem);
            b.UseSetting("PINNACLE_LICENSE_ED25519_PRIV_B64", _edPrivB64);
            b.UseSetting("PINNACLE_LICENSE_ED25519_PUB_B64", _edPubB64);
            b.UseSetting("PINNACLE_RATE_LIMIT_AUTH_PER_MIN", "200");
            b.UseSetting("PINNACLE_RATE_LIMIT_API_PER_MIN", "1000");
        });
        _client = _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (!string.IsNullOrWhiteSpace(_testDbName))
        {
            try
            {
                await using var adm = new NpgsqlConnection(_adminBaseConn);
                await adm.OpenAsync();
                await using var kill = new NpgsqlCommand(
                    "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                    adm);
                kill.Parameters.AddWithValue("db", _testDbName);
                await kill.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_testDbName}\";", adm);
                await drop.ExecuteNonQueryAsync();
            }
            catch { /* best effort cleanup */ }
        }
    }

    [Fact]
    public async Task Section8_Enforces_LeastPrivilege_CompositeFks_Rls_TenantAndOutletIsolation()
    {
        Assert.NotNull(_client);
        Assert.NotNull(_factory);

        // 1. Verify PostgreSQL role is non-superuser + NOBYPASSRLS, ALL tenant tables enforce FORCE RLS, and composite FKs + indexes exist
        await using (var adm = new NpgsqlConnection(_dbAdminConn))
        {
            await adm.OpenAsync();

            await using (var roleCmd = new NpgsqlCommand(
                "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = @r;",
                adm))
            {
                roleCmd.Parameters.AddWithValue("r", _runtimeUser);
                await using var rr = await roleCmd.ExecuteReaderAsync();
                Assert.True(await rr.ReadAsync());
                Assert.False(rr.GetBoolean(0));
                Assert.False(rr.GetBoolean(1));
            }

            // Every public table carrying tenant_id MUST have ENABLE + FORCE ROW LEVEL SECURITY + tenant_isolation_policy
            await using (var rlsAuditCmd = new NpgsqlCommand(
                """
                SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                       EXISTS (SELECT 1 FROM pg_policies p WHERE p.schemaname = 'public' AND p.tablename = c.relname AND p.policyname = 'tenant_isolation_policy')
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public'
                  AND c.relkind = 'r'
                  AND EXISTS (
                      SELECT 1 FROM information_schema.columns col
                      WHERE col.table_schema = 'public' AND col.table_name = c.relname AND col.column_name = 'tenant_id'
                  )
                ORDER BY c.relname;
                """,
                adm))
            {
                var verifiedTables = 0;
                await using var rr = await rlsAuditCmd.ExecuteReaderAsync();
                while (await rr.ReadAsync())
                {
                    verifiedTables++;
                    var tbl = rr.GetString(0);
                    Assert.True(rr.GetBoolean(1), $"Table {tbl} must have ENABLE ROW LEVEL SECURITY");
                    Assert.True(rr.GetBoolean(2), $"Table {tbl} must have FORCE ROW LEVEL SECURITY");
                    Assert.True(rr.GetBoolean(3), $"Table {tbl} must have tenant_isolation_policy");
                }
                Assert.True(verifiedTables >= 16, $"Expected >=16 tenant-scoped tables, got {verifiedTables}");
            }

            // Guarantee zero local-hub outlet operational tables leak into Control Plane database
            await using (var leakCmd = new NpgsqlCommand(
                "SELECT COUNT(*)::int FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ('invoices', 'attendance_qr_delegations', 'khata_accounts', 'customers');",
                adm))
            {
                Assert.Equal(0, Convert.ToInt32(await leakCmd.ExecuteScalarAsync()));
            }

            // Verify composite (tenant_id, outlet_id) foreign keys exist
            await using (var fkCmd = new NpgsqlCommand(
                "SELECT COUNT(*)::int FROM pg_constraint WHERE contype = 'f' AND conname LIKE 'fk_%_tenant_outlet';",
                adm))
            {
                var fkCount = Convert.ToInt32(await fkCmd.ExecuteScalarAsync());
                Assert.Equal(13, fkCount);
            }

            // Verify non-superuser runtime cannot read control_admin or mutate read-only catalog/audit tables
            await using var app = new NpgsqlConnection(_dbAppConn);
            await app.OpenAsync();

            foreach (var restrictedSql in new[]
            {
                "SELECT COUNT(*) FROM control_admin.platform_admins;",
                "SELECT COUNT(*) FROM control_admin.platform_settings;",
                "SELECT COUNT(*) FROM control_admin.admin_bootstrap_state;",
                "SELECT COUNT(*) FROM control_admin.release_artifacts;",
                "DELETE FROM public.software_releases_catalog WHERE artifact_id = 'desktop-master-setup';",
                "UPDATE public.jurisdiction_packs SET is_active = FALSE WHERE pack_id = 'IN-GST-DPDP';",
                "DELETE FROM public.store_profile_audit_logs;"
            })
            {
                await using var c = new NpgsqlCommand(restrictedSql, app);
                var ex = await Assert.ThrowsAsync<PostgresException>(() => c.ExecuteNonQueryAsync());
                Assert.Equal("42501", ex.SqlState);
            }

            // Verify runtime CAN query cloud_owner_pulse_metrics & cloud_remote_approval_queue (005 grant fixed)
            await using (var pulseRead = new NpgsqlCommand("SELECT COUNT(*) FROM public.cloud_owner_pulse_metrics;", app))
            {
                Assert.Equal(0L, Convert.ToInt64(await pulseRead.ExecuteScalarAsync()));
            }
            await using (var apprRead = new NpgsqlCommand("SELECT COUNT(*) FROM public.cloud_remote_approval_queue;", app))
            {
                Assert.Equal(0L, Convert.ToInt64(await apprRead.ExecuteScalarAsync()));
            }
        }

        // 2. Provision Tenant A (with 2 outlets: Outlet A1 & Outlet A2) and Tenant B (Outlet B1)
        var signupA = await _client.PostAsJsonAsync("/api/v1/onboarding/signup", new
        {
            legalName = "Alpha Kitchens Pvt Ltd",
            brandName = "Alpha Kitchen",
            countryCode = "IN",
            stateOrRegion = "Karnataka",
            jurisdictionPackId = "IN-GST-DPDP",
            complianceAccepted = true,
            primaryOutletCode = "ALP-01",
            primaryOutletName = "Alpha Flagship"
        });
        Assert.Equal(HttpStatusCode.Created, signupA.StatusCode);
        var docA = await signupA.Content.ReadFromJsonAsync<JsonElement>();
        var tenantA = docA.GetProperty("tenantId").GetGuid();
        var outletA1 = docA.GetProperty("primaryOutletId").GetGuid();
        var tokenA = docA.GetProperty("accessToken").GetString()!;

        var jwtSvc = _factory.Services.GetRequiredService<ControlPlaneJwtService>();
        var adminToken = jwtSvc.IssuePlatformAdminToken(Guid.NewGuid(), "tenant-auditor");

        Guid outletA2;
        using (var addOutletA2 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/tenants/{tenantA}/outlets")
        {
            Content = JsonContent.Create(new { outletCode = "ALP-02", displayName = "Alpha Express", posProfile = "QUICK_SERVICE_COUNTER" })
        })
        {
            addOutletA2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var addResp = await _client.SendAsync(addOutletA2);
            Assert.Equal(HttpStatusCode.Created, addResp.StatusCode);
            outletA2 = (await addResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outletId").GetGuid();
        }

        var signupB = await _client.PostAsJsonAsync("/api/v1/onboarding/signup", new
        {
            legalName = "Beta Hospitality LLC",
            brandName = "Beta Grill",
            countryCode = "US",
            stateOrRegion = "California",
            jurisdictionPackId = "US-SALES-TAX",
            complianceAccepted = true,
            primaryOutletCode = "BET-01",
            primaryOutletName = "Beta Downtown"
        });
        Assert.Equal(HttpStatusCode.Created, signupB.StatusCode);
        var docB = await signupB.Content.ReadFromJsonAsync<JsonElement>();
        var tenantB = docB.GetProperty("tenantId").GetGuid();
        var outletB1 = docB.GetProperty("primaryOutletId").GetGuid();
        var tokenB = docB.GetProperty("accessToken").GetString()!;

        // 3. Seed telemetry, orders, and remote approval queues for Outlet A1, Outlet A2, and Outlet B1
        var approvalA1 = Guid.NewGuid();
        var approvalA2 = Guid.NewGuid();
        var approvalB1 = Guid.NewGuid();

        await SyncOutletSampleAsync(tokenA, outletA1, "Alpha Flagship", "ORD-A1-001", 11000, approvalA1);
        await SyncOutletSampleAsync(tokenA, outletA2, "Alpha Express", "ORD-A2-001", 22000, approvalA2);
        await SyncOutletSampleAsync(tokenB, outletB1, "Beta Downtown", "ORD-B1-001", 99000, approvalB1);

        // 4. Tenant A cannot read, update, or pollute Tenant B data (nor leak Tenant B into Tenant A reports)
        using (var readB = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/me/outlets/{outletB1}"))
        {
            readB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(readB)).StatusCode);
        }

        using (var syncCrossTenant = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/sync")
        {
            Content = JsonContent.Create(new { outletId = outletB1, outletName = "Spoof", todayOrdersCount = 9, todayGrossSalesMinor = 777777L, todayTaxMinor = 0L })
        })
        {
            syncCrossTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(syncCrossTenant)).StatusCode);
        }

        using (var pulseCrossTenant = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/pulse-sync")
        {
            Content = JsonContent.Create(new
            {
                outletId = outletA1,
                cashVarianceMinor = 0L,
                voidCountToday = 0,
                refundCountToday = 0,
                unacknowledgedMarginAlerts = 0,
                overloadedKitchenStations = 0,
                pendingApprovals = new[]
                {
                    new { approvalId = Guid.NewGuid(), outletId = outletB1, requestType = "VOID", permissionCode = "pos:void", requestedByName = "X", requestedAmountMinor = 100L, requestedDiscountBps = 0, reason = "Attack", expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) }
                }
            })
        })
        {
            pulseCrossTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(pulseCrossTenant)).StatusCode);
        }

        using (var hbCrossTenant = new HttpRequestMessage(HttpMethod.Post, "/api/v1/heartbeats")
        {
            Content = JsonContent.Create(new { outletId = outletB1, appVersion = "1.0.0", dataBoundaryMode = "MODE_A" })
        })
        {
            hbCrossTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(hbCrossTenant)).StatusCode);
        }

        using (var resolveCrossTenant = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/owner/cloud/remote-approvals/{approvalB1}/resolve")
        {
            Content = JsonContent.Create(new { approve = true })
        })
        {
            resolveCrossTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(resolveCrossTenant)).StatusCode);
        }

        // Report isolation: Tenant A's full owner dashboard has ONLY A1 + A2 (33000), zero Beta Grill (99000)
        using (var dashA = new HttpRequestMessage(HttpMethod.Get, "/api/v1/owner/cloud/dashboard"))
        {
            dashA.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var dashResp = await _client.SendAsync(dashA);
            Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
            var dashJson = await dashResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, dashJson.GetProperty("totals").GetProperty("outletCount").GetInt32());
            Assert.Equal(33000L, dashJson.GetProperty("totals").GetProperty("totalGrossSalesMinorToday").GetInt64());
            Assert.DoesNotContain("ORD-B1-001", dashJson.GetRawText(), StringComparison.Ordinal);
        }

        // 5. Forged tenant header / query overrides rejected with 403 FORGED_TENANT_IDENTIFIER
        foreach (var hdrName in new[] { "X-Tenant-Id", "X-Tenant", "X-Pinnacle-Tenant-Id" })
        {
            using var forged = new HttpRequestMessage(HttpMethod.Get, "/api/v1/tenants/me/outlets");
            forged.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            forged.Headers.Add(hdrName, tenantB.ToString("D"));
            var resp = await _client.SendAsync(forged);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        using (var forgedQuery = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/me/outlets?tenantId={tenantB}"))
        {
            forgedQuery.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(forgedQuery)).StatusCode);
        }

        // 6. Direct SQL DELETE/UPDATE from Tenant A session against Tenant B rows affects 0 rows + composite FK blocks mixed tenant_id/outlet_id
        await using (var appConn = new NpgsqlConnection(_dbAppConn))
        {
            await appConn.OpenAsync();
            await using var tx = await appConn.BeginTransactionAsync();
            await using (var setCmd = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", appConn, tx))
            {
                setCmd.Parameters.AddWithValue("tid", tenantA.ToString("D"));
                await setCmd.ExecuteNonQueryAsync();
            }

            await using (var delB = new NpgsqlCommand("DELETE FROM public.outlets WHERE outlet_id = @ob;", appConn, tx))
            {
                delB.Parameters.AddWithValue("ob", outletB1);
                Assert.Equal(0, await delB.ExecuteNonQueryAsync());
            }

            await using (var updB = new NpgsqlCommand("UPDATE public.tenants SET brand_name = 'Hijacked' WHERE tenant_id = @tb;", appConn, tx))
            {
                updB.Parameters.AddWithValue("tb", tenantB);
                Assert.Equal(0, await updB.ExecuteNonQueryAsync());
            }

            // Even with tenant_id matching session (Tenant A), trying to bind Tenant B's outlet_id hits composite FK fk_license_heartbeats_tenant_outlet (23503)
            await using (var mixCmd = new NpgsqlCommand(
                "INSERT INTO public.license_heartbeats (heartbeat_id, tenant_id, outlet_id, app_version, data_boundary_mode) VALUES (@id, @ta, @ob, '1.0', 'MODE_A');",
                appConn, tx))
            {
                mixCmd.Parameters.AddWithValue("id", Guid.NewGuid());
                mixCmd.Parameters.AddWithValue("ta", tenantA);
                mixCmd.Parameters.AddWithValue("ob", outletB1);
                var pgEx = await Assert.ThrowsAsync<PostgresException>(() => mixCmd.ExecuteNonQueryAsync());
                Assert.Equal("23503", pgEx.SqlState);
            }

            await tx.RollbackAsync();
        }

        // 7. Same-Tenant Cross-Outlet Isolation: Outlet A1 token CANNOT access, push to, lease-check, or resolve Outlet A2!
        var outletA1Token = jwtSvc.IssueOutletScopedToken(tenantA, outletA1, "IN-GST-DPDP", TimeSpan.FromHours(1));

        using (var okA1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/license/lease-check")
        {
            Content = JsonContent.Create(new { outletId = outletA1, appVersion = "1.0.1" })
        })
        {
            okA1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(okA1)).StatusCode);
        }

        using (var leaseA2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/license/lease-check")
        {
            Content = JsonContent.Create(new { outletId = outletA2, appVersion = "1.0.1" })
        })
        {
            leaseA2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(leaseA2)).StatusCode);
        }

        using (var syncA2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/sync")
        {
            Content = JsonContent.Create(new { outletId = outletA2, outletName = "Alpha Express", todayOrdersCount = 5, todayGrossSalesMinor = 50000L, todayTaxMinor = 0L })
        })
        {
            syncA2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(syncA2)).StatusCode);
        }

        using (var readA2 = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/me/outlets/{outletA2}"))
        {
            readA2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(readA2)).StatusCode);
        }

        using (var resolveA2 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/owner/cloud/remote-approvals/{approvalA2}/resolve")
        {
            Content = JsonContent.Create(new { approve = true })
        })
        {
            resolveA2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(resolveA2)).StatusCode);
        }

        using (var dashScoped = new HttpRequestMessage(HttpMethod.Get, "/api/v1/owner/cloud/dashboard"))
        {
            dashScoped.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            var scResp = await _client.SendAsync(dashScoped);
            Assert.Equal(HttpStatusCode.OK, scResp.StatusCode);
            var scJson = await scResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, scJson.GetProperty("totals").GetProperty("outletCount").GetInt32());
            Assert.Equal(11000L, scJson.GetProperty("totals").GetProperty("totalGrossSalesMinorToday").GetInt64());
            Assert.DoesNotContain("ORD-A2-001", scJson.GetRawText(), StringComparison.Ordinal);
        }

        using (var pulseScoped = new HttpRequestMessage(HttpMethod.Get, "/api/v1/owner/cloud/pulse"))
        {
            pulseScoped.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletA1Token);
            var pResp = await _client.SendAsync(pulseScoped);
            Assert.Equal(HttpStatusCode.OK, pResp.StatusCode);
            var pTxt = await pResp.Content.ReadAsStringAsync();
            Assert.Contains(outletA1.ToString("D"), pTxt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(outletA2.ToString("D"), pTxt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(outletB1.ToString("D"), pTxt, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task SyncOutletSampleAsync(string bearerToken, Guid outletId, string outletName, string orderRef, long grossMinor, Guid approvalId)
    {
        using var syncReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/sync")
        {
            Content = JsonContent.Create(new
            {
                outletId,
                outletName,
                posProfile = "FULL_DINE_IN_TABLE",
                appVersion = "1.0.1",
                menuItemCount = 5,
                activeTablesCount = 1,
                pendingOutboxCount = 0,
                todayOrdersCount = 1,
                todayGrossSalesMinor = grossMinor,
                todayTaxMinor = 500L,
                recentOrders = new[]
                {
                    new { localOrderRef = orderRef, channel = "DINE_IN", orderTotalMinor = grossMinor, taxMinor = 500L, itemCount = 1, status = "SETTLED", occurredAtUtc = DateTimeOffset.UtcNow }
                }
            })
        };
        syncReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        Assert.Equal(HttpStatusCode.OK, (await _client!.SendAsync(syncReq)).StatusCode);

        using var pulseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/pulse-sync")
        {
            Content = JsonContent.Create(new
            {
                outletId,
                cashVarianceMinor = 0L,
                voidCountToday = 0,
                refundCountToday = 0,
                unacknowledgedMarginAlerts = 0,
                overloadedKitchenStations = 0,
                pendingApprovals = new[]
                {
                    new { approvalId, outletId, requestType = "DISCOUNT", permissionCode = "pos:discount", requestedByName = "Staff", requestedAmountMinor = 500L, requestedDiscountBps = 1000, reason = "VIP", expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(15) }
                }
            })
        };
        pulseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(pulseReq)).StatusCode);
    }
}
