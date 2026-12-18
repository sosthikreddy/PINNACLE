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

using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Pinnacle.Data.Importing;
using Pinnacle.Data.Migrations;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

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

        app.MapPost("/api/staff/orders/void", (HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var audience = ctx.Request.Headers["X-Token-Audience"].FirstOrDefault() ?? string.Empty;
            var roleText = ctx.Request.Headers["X-Staff-Role"].FirstOrDefault();
            var parsedRole = Enum.TryParse<StaffRole>(roleText, true, out var r) ? r : (StaffRole?)null;
            var outletId = Guid.TryParse(ctx.Request.Headers["X-Outlet-Id"].FirstOrDefault(), out var oid) ? oid : Guid.NewGuid();
            var tenantId = Guid.TryParse(ctx.Request.Headers["X-Tenant-Id"].FirstOrDefault(), out var tid) ? tid : Guid.NewGuid();

            var decision = engine.ValidateStaffEndpointAccess(audience, parsedRole, tenantId, outletId);
            if (!decision.Allowed)
            {
                return Results.Json(new { code = decision.DenialCode, message = decision.Message }, statusCode: 403);
            }
            return Results.Ok(new { status = "AUTHORIZED" });
        });

        app.MapGet("/api/outlet/menu/template.csv", () =>
        {
            var csv = MenuBulkCsvCodec.FormatSampleTemplateCsv();
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", "pinnacle-menu-template.csv");
        });

        app.MapPost("/api/outlet/menu/auth-check", ([FromBody] MenuPinVerifyRequest body, HttpContext ctx) =>
        {
            if (IsOwnerPinMatch(body.Pin, ownerMenuPin) || IsOwnerStaffHeaderAuthorized(ctx))
            {
                return Results.Ok(new { authorized = true });
            }
            return Results.Json(new { authorized = false, code = "INVALID_OWNER_PIN" }, statusCode: 401);
        });

        app.MapGet("/api/outlet/menu", (HttpContext ctx, GuestQrHostEngine engine) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogRead, out var denyResult))
            {
                return denyResult!;
            }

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

        app.MapGet("/api/outlet/menu/download.csv", ([FromQuery] string? skus, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogRead, out var denyResult))
            {
                return denyResult!;
            }

            var filter = string.IsNullOrWhiteSpace(skus)
                ? null
                : skus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var csv = engine.ExportCatalogCsv(filter, includeUtf8Bom: true);
            var filename = $"pinnacle-menu-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv";
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", filename);
        });

        app.MapGet("/api/outlet/menu/download.json", (HttpContext ctx, GuestQrHostEngine engine) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogRead, out var denyResult))
            {
                return denyResult!;
            }

            var items = engine.GetPublicMenu();
            return Results.Ok(new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                totalCount = items.Count,
                items
            });
        });

        app.MapPost("/api/outlet/menu/bulk-upload/preview", ([FromBody] BulkMenuCsvRequest body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var preview = engine.PreviewBulkMenuUpload(body.CsvContent);
            return Results.Json(preview, statusCode: preview.CanCommit ? 200 : 422);
        });

        app.MapPost("/api/outlet/menu/bulk-upload/commit", ([FromBody] BulkMenuCsvRequest body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var actor = ctx.Request.Headers["X-Actor-Label"].FirstOrDefault() ?? "OutletOwner";
            var res = engine.CommitBulkMenuUpload(body.CsvContent, actor);
            return Results.Json(res, statusCode: res.Committed ? 200 : 422);
        });

        app.MapPost("/api/outlet/menu/batches/{batchId:guid}/undo", (Guid batchId, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var res = engine.UndoUploadBatch(batchId);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/outlet/menu/bulk-edit", ([FromBody] BulkMenuEditCommand body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var res = engine.BulkEditMenu(body);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/outlet/menu/bulk-remove", ([FromBody] BulkMenuRemoveCommand body, HttpContext ctx, GuestQrHostEngine engine, LocalLicenseAndSyncEngine licenseSync) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            var lic = licenseSync.EvaluateAccess("menu_media");
            if (!lic.Allowed) return Results.Json(new { code = lic.Code, message = lic.Message }, statusCode: lic.HttpStatus);

            var res = engine.BulkRemoveMenu(body);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapGet("/api/outlet/license/status", (LocalLicenseAndSyncEngine licenseSync) =>
        {
            return Results.Ok(new
            {
                license = licenseSync.GetStatusSnapshot(),
                compactOutbox = licenseSync.GetCompactStorageStats()
            });
        });

        app.MapPost("/api/outlet/license/activate", async ([FromBody] ActivationKitPayload body, HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            licenseSync.ActivateWithKit(body);
            var (reachable, state) = await licenseSync.SyncLeaseAndOutboxNowAsync(ct);
            return Results.Ok(new { activated = true, cloudReachable = reachable, license = state });
        });

        app.MapPost("/api/outlet/license/master-activate", async ([FromBody] MasterLoginActivateRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
            var res = await licenseSync.MasterActivateViaCloudAsync(body, ct);
            if (!res.Activated)
            {
                return Results.Json(new { activated = false, code = res.Code, message = res.Message }, statusCode: res.HttpStatus);
            }
            return Results.Ok(new { activated = true, code = res.Code, message = res.Message, license = res.State });
        });

        app.MapPost("/api/outlet/license/sync-now", async (HttpContext ctx, LocalLicenseAndSyncEngine licenseSync, CancellationToken ct) =>
        {
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogRead, out var denyResult))
            {
                return denyResult!;
            }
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
            if (!IsOwnerAuthorized(ctx, ownerMenuPin, Permissions.CatalogWrite, out var denyResult))
            {
                return denyResult!;
            }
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

    private static bool IsOwnerPinMatch(string? suppliedPin, string? configuredPin)
    {
        if (string.IsNullOrWhiteSpace(configuredPin) || string.IsNullOrWhiteSpace(suppliedPin))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(configuredPin.Trim());
        var actualBytes = Encoding.UTF8.GetBytes(suppliedPin.Trim());
        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private static bool IsOwnerStaffHeaderAuthorized(HttpContext ctx)
    {
        var audience = ctx.Request.Headers["X-Token-Audience"].FirstOrDefault() ?? string.Empty;
        var roleText = ctx.Request.Headers["X-Staff-Role"].FirstOrDefault();
        if (!Enum.TryParse<StaffRole>(roleText, true, out var role) || role != StaffRole.Owner)
        {
            return false;
        }

        var outletId = Guid.TryParse(ctx.Request.Headers["X-Outlet-Id"].FirstOrDefault(), out var oid) ? oid : Guid.Empty;
        var tenantId = Guid.TryParse(ctx.Request.Headers["X-Tenant-Id"].FirstOrDefault(), out var tid) ? tid : Guid.Empty;
        if (outletId == Guid.Empty || tenantId == Guid.Empty)
        {
            return false;
        }

        var subject = new AuthorizationSubject(audience, Guid.NewGuid(), tenantId, role, new HashSet<Guid> { outletId }, new HashSet<string>());
        return RbacPolicyEngine.Evaluate(subject, outletId, Permissions.CatalogWrite, DateTimeOffset.UtcNow).Allowed;
    }

    private static bool IsOwnerAuthorized(HttpContext ctx, string? configuredPin, string permission, out IResult? denyResult)
    {
        var headerPin = ctx.Request.Headers["X-Owner-Pin"].FirstOrDefault();
        if (IsOwnerPinMatch(headerPin, configuredPin))
        {
            denyResult = null;
            return true;
        }

        var audience = ctx.Request.Headers["X-Token-Audience"].FirstOrDefault() ?? string.Empty;
        var roleText = ctx.Request.Headers["X-Staff-Role"].FirstOrDefault();
        if (Enum.TryParse<StaffRole>(roleText, true, out var parsedRole) &&
            Guid.TryParse(ctx.Request.Headers["X-Outlet-Id"].FirstOrDefault(), out var oid) &&
            Guid.TryParse(ctx.Request.Headers["X-Tenant-Id"].FirstOrDefault(), out var tid))
        {
            var subject = new AuthorizationSubject(audience, Guid.NewGuid(), tid, parsedRole, new HashSet<Guid> { oid }, new HashSet<string>());
            var decision = RbacPolicyEngine.Evaluate(subject, oid, permission, DateTimeOffset.UtcNow);
            if (decision.Allowed && (permission == Permissions.CatalogRead || parsedRole == StaffRole.Owner))
            {
                denyResult = null;
                return true;
            }
            denyResult = Results.Json(new { code = "OWNER_ROLE_REQUIRED", message = decision.Message }, statusCode: 403);
            return false;
        }

        denyResult = Results.Json(new { code = "OWNER_PIN_OR_STAFF_TOKEN_REQUIRED" }, statusCode: 401);
        return false;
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
        var dataDir = Environment.GetEnvironmentVariable("PINNACLE_MENU_DATA_DIR")
            ?? Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dataDir);

        var ownerPin = Environment.GetEnvironmentVariable("PINNACLE_OWNER_PIN");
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

        var engine = new GuestQrHostEngine(persistDirectory: dataDir);
        var demoOutlet = Guid.TryParse(Environment.GetEnvironmentVariable("PINNACLE_OUTLET_ID"), out var oid) ? oid : Guid.NewGuid();
        var demoTenant = Guid.TryParse(Environment.GetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID"), out var tid) ? tid : Guid.NewGuid();
        var demoSession = engine.IssueTableQrSession(demoTenant, demoOutlet, Guid.NewGuid(), "Table-T01");
        engine.SetDemoQrTokenId(demoSession.TokenId);
        var outletPgConn = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_PG_CONN");
        if (!string.IsNullOrWhiteSpace(outletPgConn))
        {
            builder.Services.AddSingleton(new LocalPosPhase1Endpoints.OutletPgRegistry(outletPgConn, dataDir));
        }

        builder.Services.AddSingleton(engine);
        builder.Services.AddSingleton(sp => new LocalLicenseAndSyncEngine(sp.GetRequiredService<GuestQrHostEngine>(), dataDir));
        builder.Services.AddHostedService<LicenseAndCloudSyncBackgroundService>();
        builder.Services.AddResponseCompression();

        var app = builder.Build();
        if (!string.IsNullOrWhiteSpace(outletPgConn))
        {
            OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(outletPgConn).GetAwaiter().GetResult();
        }
        app.UseResponseCompression();
        var wwwrootDir = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(wwwrootDir))
        {
            var provider = new PhysicalFileProvider(wwwrootDir);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/local-pos" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/menu-studio" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/direct-order" });
        }

        LocalQrHostAppBuilder.MapGuestQrEndpoints(app, ownerPin);
        LocalQrHostAppBuilder.MapPhase1Routes(app, ownerPin);
        LocalQrHostAppBuilder.MapPhase2And3Routes(app, ownerPin);
        LocalPosVerticalEndpoints.MapVerticalEndpoints(app, ownerPin);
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
