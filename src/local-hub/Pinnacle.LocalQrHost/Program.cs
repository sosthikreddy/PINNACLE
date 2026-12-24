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
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Pinnacle.Data.Importing;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Network;

namespace Pinnacle.LocalQrHost;

public sealed record GuestFeedbackPostRequest(int StarRating, string? Comment);
public sealed record GuestCartPostRequest(IReadOnlyList<GuestCartLineInput> Lines);
public sealed record BulkMenuCsvRequest(string CsvContent);
public sealed record MenuPinVerifyRequest(string Pin);

public static class LocalQrHostAppBuilder
{
    public static void MapGuestQrEndpoints(WebApplication app, string? ownerMenuPin = null)
    {
        app.MapGet("/api/guest/demo-session", (GuestQrHostEngine engine) =>
        {
            return Results.Ok(new { tokenId = engine.DemoQrTokenId });
        });

        app.MapGet("/api/guest/{tokenId}/menu", (string tokenId, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            return Results.Ok(new { table = session.TableLabel, outletId = session.OutletId, items = engine.GetPublicMenu() });
        });

        app.MapPost("/api/guest/{tokenId}/cart", (string tokenId, [FromBody] GuestCartPostRequest body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync) =>
        {
            var lic = licenseSync.EvaluateAccess("qr_ordering");
            if (!lic.Allowed)
            {
                return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);
            }

            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            var cart = engine.SubmitPendingCart(session, body.Lines);
            return Results.Ok(cart);
        });

        app.MapGet("/api/guest/{tokenId}/ebill", (string tokenId, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            return Results.Ok(new { ebill = engine.GetEBill(tokenId) ?? "PENDING_SETTLEMENT" });
        });

        app.MapPost("/api/guest/{tokenId}/feedback", (string tokenId, [FromBody] GuestFeedbackPostRequest body, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            var saved = engine.SubmitZeroGatedFeedback(body.StarRating, body.Comment, "https://g.page/r/pinnacle-outlet/review");
            return Results.Ok(saved);
        });

        app.MapPost("/api/staff/orders/void", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore,
                requireStaffSubject: true, requiredPermission: Permissions.OrderVoidPostKot,
                checkLicense: false, requirePg: false, ct: ct);
            if (!auth.Allowed)
            {
                return auth.DenyResult!;
            }
            return Results.Ok(new { status = "AUTHORIZED", actorUserId = auth.Actor!.UserId, role = auth.Actor.Role.ToString() });
        });

        app.MapGet("/api/outlet/menu/template.csv", () =>
        {
            var csv = MenuBulkCsvCodec.FormatSampleTemplateCsv();
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", "pinnacle-menu-template.csv");
        });

        app.MapPost("/api/outlet/menu/auth-check", async ([FromBody] MenuPinVerifyRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, LocalHubTokenAuthority tokenAuthority, CancellationToken ct) =>
        {
            if (IsOwnerPinMatch(body.Pin, ownerMenuPin))
            {
                var lic = licSync.GetStatusSnapshot();
                var ownerUid = lic.TenantId != Guid.Empty ? lic.TenantId : Guid.NewGuid();
                var (tok, _, exp) = tokenAuthority.IssueSignedToken(
                    lic.TenantId, lic.OutletId, ownerUid, "Outlet Owner", StaffRole.Owner, 10_000, -1, lic.OutletId);
                return Results.Ok(new { authorized = true, operatorToken = tok, expiresAtUtc = exp });
            }

            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore,
                requireStaffSubject: true, requiredPermission: Permissions.CatalogWrite,
                checkLicense: false, requirePg: false, ct: ct);
            if (auth.Allowed && auth.Actor?.Role == StaffRole.Owner)
            {
                return Results.Ok(new { authorized = true });
            }
            return Results.Json(new { authorized = false, code = "INVALID_OWNER_PIN" }, statusCode: 401);
        });

        app.MapGet("/api/outlet/menu", async (HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licSync, ownerMenuPin, Permissions.CatalogRead, ct);
            if (!ok) return denyResult!;

            var items = engine.GetPublicMenu();
            var categories = items.Select(i => i.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c).ToList();
            return Results.Ok(new
            {
                totalCount = items.Count,
                availableCount = items.Count(i => i.Is86Available),
                categories,
                items,
                batches = engine.GetRecentUploadBatches()
            });
        });

        app.MapGet("/api/outlet/menu/download.csv", async ([FromQuery] string? skus, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licSync, ownerMenuPin, Permissions.CatalogRead, ct);
            if (!ok) return denyResult!;

            var filter = string.IsNullOrWhiteSpace(skus)
                ? null
                : skus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var csv = engine.ExportCatalogCsv(filter, includeUtf8Bom: true);
            var filename = $"pinnacle-menu-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv";
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", filename);
        });

        app.MapGet("/api/outlet/menu/download.json", async (HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licSync, ownerMenuPin, Permissions.CatalogRead, ct);
            if (!ok) return denyResult!;

            var items = engine.GetPublicMenu();
            return Results.Ok(new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                totalCount = items.Count,
                items
            });
        });

        app.MapPost("/api/outlet/menu/bulk-upload/preview", async ([FromBody] BulkMenuCsvRequest body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var preview = engine.PreviewBulkMenuUpload(body.CsvContent);
            return Results.Json(preview, statusCode: preview.CanCommit ? 200 : 422);
        });

        app.MapPost("/api/outlet/menu/bulk-upload/commit", async ([FromBody] BulkMenuCsvRequest body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, actor) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var actorLabel = actor is not null ? $"{actor.Role}:{actor.UserId:D}" : "OutletOwner";
            var res = engine.CommitBulkMenuUpload(body.CsvContent, actorLabel);
            return Results.Json(res, statusCode: res.Committed ? 200 : 422);
        });

        app.MapPost("/api/outlet/menu/batches/{batchId:guid}/undo", async (Guid batchId, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var res = engine.UndoUploadBatch(batchId);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/outlet/menu/bulk-edit", async ([FromBody] BulkMenuEditCommand body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var res = engine.BulkEditMenu(body);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/outlet/menu/bulk-remove", async ([FromBody] BulkMenuRemoveCommand body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var res = engine.BulkRemoveMenu(body);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/outlet/menu/items", async ([FromBody] SingleMenuItemUpsertRequest body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            try
            {
                var item = engine.UpsertSingleMenuItem(body);
                return Results.Ok(new { item, totalCount = engine.GetPublicMenu().Count });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
            {
                return Results.BadRequest(new { code = "INVALID_MENU_ITEM", message = ex.Message });
            }
        });

        app.MapDelete("/api/outlet/menu/items/{itemId:guid}", async (Guid itemId, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var removed = engine.DeleteMenuItem(itemId);
            return removed
                ? Results.Ok(new { removed = true, itemId, totalCount = engine.GetPublicMenu().Count })
                : Results.NotFound(new { code = "MENU_ITEM_NOT_FOUND" });
        });

        app.MapPost("/api/outlet/menu/seed-starter", async (HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, actor) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var lic = licenseSync.EvaluateAccess("pos_core");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var (added, total) = engine.SeedStarterHospitalityMenu();
            object? starterDb = null;
            var pg = ctx.RequestServices.GetService<LocalPosPhase1Endpoints.OutletPgRegistry>();
            if (pg is not null && actor is not null)
            {
                starterDb = await LocalPosPhase1Endpoints.SeedStarterOutletDataAsync(pg, licenseSync.GetStatusSnapshot(), actor, ct);
            }
            return Results.Ok(new { addedMenuItems = added, totalMenuItems = total, starterPack = starterDb });
        });

        app.MapGet("/api/outlet/license/status", async (HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var staffAuth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licenseSync, ownerMenuPin, PlatformModuleFlags.PosCore,
                requireStaffSubject: true, requiredPermission: null, checkLicense: false, requirePg: false, ct: ct);
            var full = licenseSync.GetStatusSnapshot();
            if (!staffAuth.Allowed)
            {
                return Results.Ok(new
                {
                    license = new
                    {
                        full.IsActivated,
                        full.LicenseStatus,
                        full.RevocationReason,
                        full.PosProfile,
                        full.EnabledModules,
                        full.OutletName,
                        full.StoreProfile
                    },
                    compactOutbox = (object?)null
                });
            }

            return Results.Ok(new
            {
                license = full,
                compactOutbox = licenseSync.GetCompactStorageStats()
            });
        });

        app.MapPost("/api/outlet/license/activate", async ([FromBody] ActivationKitPayload body, HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            licenseSync.ActivateWithKit(body);
            var (reachable, state) = await licenseSync.SyncLeaseAndOutboxNowAsync(ct);
            return Results.Ok(new { activated = true, cloudReachable = reachable, license = state });
        });

        app.MapPost("/api/outlet/license/master-activate", async ([FromBody] MasterLoginActivateRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogWrite, ct);
            if (!ok) return denyResult!;
            var res = await licenseSync.MasterActivateViaCloudAsync(body, ct);
            if (!res.Activated)
            {
                return Results.Json(new { activated = false, code = res.Code, message = res.Message }, statusCode: res.HttpStatus);
            }
            return Results.Ok(new { activated = true, code = res.Code, message = res.Message, license = res.State });
        });

        app.MapPost("/api/outlet/license/sync-now", async (HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.CatalogRead, ct);
            if (!ok) return denyResult!;
            var (reachable, state) = await licenseSync.SyncLeaseAndOutboxNowAsync(ct);
            return Results.Ok(new
            {
                cloudReachable = reachable,
                license = state,
                compactOutbox = licenseSync.GetCompactStorageStats()
            });
        });

        app.MapPost("/api/outlet/pos/orders", async ([FromBody] LocalPosOrderRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            var (ok, denyResult, _) = await IsOwnerAuthorizedAsync(ctx, licenseSync, ownerMenuPin, Permissions.OrderSettleInvoice, ct);
            if (!ok) return denyResult!;
            var (accepted, httpStatus, code, order) = licenseSync.RecordLocalPosOrder(body);
            if (!accepted)
            {
                return Results.Json(new { code, message = licenseSync.EvaluateAccess("pos_core").Message }, statusCode: httpStatus);
            }
            var (synced, state) = await licenseSync.SyncLeaseAndOutboxNowAsync(ct);
            return Results.Ok(new
            {
                order,
                syncedToCloud = synced,
                licenseStatus = state.LicenseStatus,
                compactOutbox = licenseSync.GetCompactStorageStats()
            });
        });
    }

    private static bool IsOwnerPinMatch(string? suppliedPin, string? configuredPin) =>
        LocalPosPhase1Endpoints.IsConstantTimePinMatch(suppliedPin, configuredPin);

    private static async Task<(bool Allowed, IResult? DenyResult, AuthorizationSubject? Actor)> IsOwnerAuthorizedAsync(
        HttpContext ctx,
        LocalLicenseAndSyncEngine licSync,
        string? configuredPin,
        string permission,
        CancellationToken ct)
    {
        var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
            ctx, licSync, configuredPin, PlatformModuleFlags.PosCore,
            requireStaffSubject: true, requiredPermission: permission,
            checkLicense: false, requirePg: false, ct: ct);
        if (!auth.Allowed)
        {
            return (false, auth.DenyResult, auth.Actor);
        }

        if (permission != Permissions.CatalogRead && permission != Permissions.OrderSettleInvoice && auth.Actor!.Role != StaffRole.Owner)
        {
            return (false, Results.Json(new { code = "OWNER_ROLE_REQUIRED", message = "Owner authorization is required for catalog writes or outlet activation." }, statusCode: 403), auth.Actor);
        }

        return (true, null, auth.Actor);
    }

    public static void MapPhase1Routes(WebApplication app, string? ownerMenuPin = null) =>
        LocalPosPhase1Endpoints.MapLocalPosPhase1Endpoints(app, ownerMenuPin);

    public static void MapPhase2And3Routes(WebApplication app, string? ownerMenuPin = null) =>
        LocalPosPhase2And3Endpoints.MapLocalPosPhase2And3Endpoints(app, ownerMenuPin);
}

public class Program
{
    private static readonly object PinFileInitLock = new();

    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        static string? GetCfg(IConfiguration cfg, string key)
        {
            var val = cfg[key] ?? Environment.GetEnvironmentVariable(key);
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }

        var dataDir = GetCfg(builder.Configuration, "PINNACLE_MENU_DATA_DIR")
            ?? Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dataDir);

        var ownerPin = GetCfg(builder.Configuration, "PINNACLE_OWNER_PIN");
        if (string.IsNullOrWhiteSpace(ownerPin))
        {
            var pinFile = Path.Combine(dataDir, "owner-pin.txt");
            lock (PinFileInitLock)
            {
                if (File.Exists(pinFile))
                {
                    ownerPin = File.ReadAllText(pinFile).Trim();
                }
                if (string.IsNullOrWhiteSpace(ownerPin))
                {
                    ownerPin = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
                    var tmpPinFile = Path.Combine(dataDir, $"owner-pin.{Guid.NewGuid():N}.tmp");
                    File.WriteAllText(tmpPinFile, ownerPin);
                    File.Move(tmpPinFile, pinFile, overwrite: true);
                }
            }
            Console.WriteLine($"PINNACLE Local Menu Studio PIN ready in {pinFile}");
        }

        var tokenAuthority = new LocalHubTokenAuthority(persistDirectory: dataDir);
        builder.Services.AddSingleton(tokenAuthority);

        var engine = new GuestQrHostEngine(persistDirectory: dataDir);
        var demoOutlet = Guid.TryParse(GetCfg(builder.Configuration, "PINNACLE_OUTLET_ID"), out var oid) ? oid : Guid.NewGuid();
        var demoTenant = Guid.TryParse(GetCfg(builder.Configuration, "PINNACLE_OUTLET_TENANT_ID"), out var tid) ? tid : Guid.NewGuid();
        var demoSession = engine.IssueTableQrSession(demoTenant, demoOutlet, Guid.NewGuid(), "Table-T01");
        engine.SetDemoQrTokenId(demoSession.TokenId);
        var (outletPgConn, pgDiagError) = OutletPostgresProvisioner.ResolveAndEnsureOutletDatabase(builder.Configuration);
        builder.Services.AddSingleton(new LocalPosPhase1Endpoints.OutletPgDiagnosticState(pgDiagError, GetCfg(builder.Configuration, "PINNACLE_CONTROLPLANE_URL")));
        if (!string.IsNullOrWhiteSpace(outletPgConn))
        {
            try
            {
                OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(outletPgConn).GetAwaiter().GetResult();
                builder.Services.AddSingleton(new LocalPosPhase1Endpoints.OutletPgRegistry(outletPgConn, dataDir, tokenAuthority, builder.Environment.IsProduction()));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[PINNACLE LocalQrHost] Outlet PG initialization warning: {ex.Message}");
            }
        }

        builder.Services.AddSingleton(engine);
        builder.Services.AddSingleton(sp => new LocalLicenseAndSyncEngine(sp.GetRequiredService<GuestQrHostEngine>(), dataDir));
        builder.Services.AddHostedService<LicenseAndCloudSyncBackgroundService>();
        builder.Services.AddResponseCompression();

        const long MaxLocalHubBodyBytes = 4 * 1024 * 1024;
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = MaxLocalHubBodyBytes;
        });

        var trustedProxiesRaw = GetCfg(builder.Configuration, "PINNACLE_TRUSTED_PROXIES");
        builder.Services.Configure<ForwardedHeadersOptions>(opts =>
        {
            opts.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            opts.KnownNetworks.Clear();
            opts.KnownProxies.Clear();
            foreach (var proxyEntry in NetworkBoundaryPolicy.ParseList(trustedProxiesRaw))
            {
                if (NetworkBoundaryPolicy.TryParseCidr(proxyEntry, out var netIp, out var prefix))
                {
                    opts.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(netIp, prefix));
                }
                else if (IPAddress.TryParse(proxyEntry, out var singleIp))
                {
                    opts.KnownProxies.Add(singleIp);
                }
            }
        });

        var corsAllowedOriginsRaw = GetCfg(builder.Configuration, "PINNACLE_CORS_ALLOWED_ORIGINS");
        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                policy.SetIsOriginAllowed(origin =>
                        NetworkBoundaryPolicy.IsCorsOriginAllowed(origin, corsAllowedOriginsRaw, builder.Environment.IsProduction()))
                      .AllowAnyHeader()
                      .WithMethods("GET", "POST", "PUT", "DELETE", "OPTIONS");
            });
        });

        var authRatePerMin = NetworkBoundaryPolicy.ParseRateLimitPerMinute(GetCfg(builder.Configuration, "PINNACLE_RATE_LIMIT_AUTH_PER_MIN"), 40);
        var apiRatePerMin = NetworkBoundaryPolicy.ParseRateLimitPerMinute(GetCfg(builder.Configuration, "PINNACLE_RATE_LIMIT_API_PER_MIN"), 600);
        builder.Services.AddRateLimiter(opts =>
        {
            opts.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            opts.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.Headers["Retry-After"] = "60";
                await ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "RATE_LIMIT_EXCEEDED" }, ct);
            };
            opts.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpCtx =>
            {
                var resolvedIp = NetworkBoundaryPolicy.ResolveTrustedClientIp(
                    httpCtx.Connection.RemoteIpAddress,
                    httpCtx.Request.Headers["X-Real-IP"].FirstOrDefault(),
                    httpCtx.Request.Headers["X-Forwarded-For"].FirstOrDefault(),
                    trustedProxiesRaw)?.ToString() ?? "local-test";

                var path = httpCtx.Request.Path.Value ?? string.Empty;
                var isAuth = path.StartsWith("/api/local-pos/auth/", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/api/outlet/menu/auth-check", StringComparison.OrdinalIgnoreCase);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"{(isAuth ? "auth" : "api")}:{resolvedIp}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = isAuth ? authRatePerMin : apiRatePerMin,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });
        });

        var app = builder.Build();

        var allowPublicDirectPos = string.Equals(GetCfg(builder.Configuration, "PINNACLE_ALLOW_PUBLIC_DIRECT_LOCAL_POS"), "true", StringComparison.OrdinalIgnoreCase);
        app.Use(async (ctx, next) =>
        {
            foreach (var kv in NetworkBoundaryPolicy.BuildSecurityHeaders(
                ctx.Request.IsHttps,
                isStrictAdminOrigin: false,
                ctx.Request.Path.StartsWithSegments("/api")))
            {
                ctx.Response.Headers[kv.Key] = kv.Value;
            }

            if (ctx.Request.ContentLength is > MaxLocalHubBodyBytes)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await ctx.Response.WriteAsJsonAsync(new { error = "PAYLOAD_TOO_LARGE" }, ctx.RequestAborted);
                return;
            }

            // Internal operational boundary in Production: allow offline RFC1918 LAN, loopback, and trusted reverse proxies;
            // block raw unproxied public internet access to internal POS/staff endpoints (signed payment webhooks excluded).
            var p = ctx.Request.Path;
            var isInternalPosRoute = (p.StartsWithSegments("/api/local-pos") && !p.StartsWithSegments("/api/local-pos/payments/webhooks"))
                || p.StartsWithSegments("/api/outlet")
                || p.StartsWithSegments("/api/staff");
            if (app.Environment.IsProduction() && isInternalPosRoute && !allowPublicDirectPos)
            {
                var peer = ctx.Connection.RemoteIpAddress;
                var allowedBoundary = NetworkBoundaryPolicy.IsPrivateOrLoopbackLanIp(peer)
                    || NetworkBoundaryPolicy.IsTrustedProxyPeer(peer, trustedProxiesRaw);
                if (!allowedBoundary)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsJsonAsync(new { error = "DIRECT_INTERNAL_API_FORBIDDEN", message = "Internal outlet operational APIs must be accessed via store LAN or trusted TLS gateway." }, ctx.RequestAborted);
                    return;
                }
            }

            await next();
        });

        app.UseForwardedHeaders();
        app.UseResponseCompression();
        app.UseCors();
        app.UseRateLimiter();
        var wwwrootDir = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(wwwrootDir))
        {
            var provider = new PhysicalFileProvider(wwwrootDir);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/local-pos" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/menu-studio" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/direct-order" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/guest" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/install-apps" });
        }

        LocalQrHostAppBuilder.MapGuestQrEndpoints(app, ownerPin);
        LocalQrHostAppBuilder.MapPhase1Routes(app, ownerPin);
        LocalQrHostAppBuilder.MapPhase2And3Routes(app, ownerPin);
        LocalPosVerticalEndpoints.MapVerticalEndpoints(app, ownerPin);
        LocalPosPhase4And5Endpoints.MapPhase4And5Routes(app, ownerPin);
        app.MapGet("/health", () => Results.Ok(new { service = "Pinnacle.LocalQrHost", status = "healthy", menuCount = engine.GetPublicMenu().Count }));
        var indexHtmlPath = Path.Combine(wwwrootDir, "index.html");
        if (File.Exists(indexHtmlPath))
        {
            app.MapFallback(async ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/health"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.SendFileAsync(indexHtmlPath, ctx.RequestAborted);
            });
        }
        app.Run();
    }
}
