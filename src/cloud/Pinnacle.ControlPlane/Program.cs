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
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Pinnacle.ControlPlane.Data;
using Pinnacle.ControlPlane.Endpoints;
using Pinnacle.Domain.Compliance;
using Pinnacle.Domain.Enums;
using Pinnacle.Security.Licensing;
using Pinnacle.Security.Network;

if (args.Contains("--generate-ec256-pem", StringComparer.OrdinalIgnoreCase))
{
    using var ecdsa = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    Console.Write(ecdsa.ExportPkcs8PrivateKeyPem());
    return;
}

if (args.Contains("--generate-ed25519-keypair", StringComparer.OrdinalIgnoreCase))
{
    var kp = Ed25519LicenseAuthority.GenerateKeyPair();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        algorithm = "Ed25519",
        createdAtUtc = DateTimeOffset.UtcNow.ToString("o"),
        privateKeyB64 = Convert.ToBase64String(kp.PrivateKey32),
        publicKeyB64 = Convert.ToBase64String(kp.PublicKey32)
    }));
    return;
}

var builder = WebApplication.CreateBuilder(args);

string? GetCfg(string key)
{
    var val = builder.Configuration[key] ?? Environment.GetEnvironmentVariable(key);
    return string.IsNullOrWhiteSpace(val) ? null : val;
}

var adminConn = GetCfg("PINNACLE_PG_ADMIN_CONN")
    ?? builder.Configuration.GetConnectionString("ControlPlaneAdmin")
    ?? string.Empty;

var appConn = GetCfg("PINNACLE_PG_APP_CONN")
    ?? builder.Configuration.GetConnectionString("ControlPlaneApp")
    ?? string.Empty;

var jwtPemFile = GetCfg("PINNACLE_CONTROLPLANE_JWT_PEM_FILE");
var jwtPem = !string.IsNullOrWhiteSpace(jwtPemFile) && File.Exists(jwtPemFile)
    ? File.ReadAllText(jwtPemFile)
    : GetCfg("PINNACLE_CONTROLPLANE_JWT_PEM");
var jwtService = new ControlPlaneJwtService(jwtPem);

var edPrivB64 = GetCfg("PINNACLE_LICENSE_ED25519_PRIV_B64");
var licenseKeyPair = string.IsNullOrWhiteSpace(edPrivB64)
    ? Ed25519LicenseAuthority.GenerateKeyPair()
    : new Ed25519KeyPair(
        Convert.FromBase64String(edPrivB64),
        Convert.FromBase64String(GetCfg("PINNACLE_LICENSE_ED25519_PUB_B64") ?? throw new InvalidOperationException("PINNACLE_LICENSE_ED25519_PUB_B64 required when private key is configured.")));

builder.Services.AddSingleton(jwtService);
builder.Services.AddSingleton(licenseKeyPair);
builder.Services.AddSingleton(new SignedDownloadTokenService(licenseKeyPair));
builder.Services.AddSingleton(_ => new TenantDbSessionFactory(appConn, adminConn));
builder.Services.AddResponseCompression();

const long MaxControlPlaneBodyBytes = 4 * 1024 * 1024;
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = MaxControlPlaneBodyBytes;
});

var trustedProxiesRaw = GetCfg("PINNACLE_TRUSTED_PROXIES");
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

var corsAllowedOriginsRaw = GetCfg("PINNACLE_CORS_ALLOWED_ORIGINS");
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

var authRatePerMin = NetworkBoundaryPolicy.ParseRateLimitPerMinute(GetCfg("PINNACLE_RATE_LIMIT_AUTH_PER_MIN"), 40);
var apiRatePerMin = NetworkBoundaryPolicy.ParseRateLimitPerMinute(GetCfg("PINNACLE_RATE_LIMIT_API_PER_MIN"), 300);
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
        var isAuth = path.StartsWith("/api/v1/admin/auth/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/v1/client/auth/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/v1/owner/auth/", StringComparison.OrdinalIgnoreCase);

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

if (!string.IsNullOrWhiteSpace(adminConn))
{
    var migrator = new ControlPlaneMigrator(adminConn);
    var isolatedControlPlaneDir = Path.Combine(AppContext.BaseDirectory, "Migrations", "ControlPlane");
    var migrationsDir = Directory.Exists(isolatedControlPlaneDir)
        ? isolatedControlPlaneDir
        : Path.Combine(AppContext.BaseDirectory, "Migrations");
    await migrator.ApplyMigrationsAsync(migrationsDir);
}

if (args.Contains("--set-admin-credentials", StringComparer.OrdinalIgnoreCase))
{
    var admUser = GetCfg("PINNACLE_SETUP_ADMIN_USER")?.Trim();
    var admPass = GetCfg("PINNACLE_SETUP_ADMIN_PASS");
    string cliPassErr = string.Empty;
    if (string.IsNullOrWhiteSpace(admUser) || !SaasPlatformFlowEndpoints.IsStrongAdminPassword(admPass, out cliPassErr) || string.IsNullOrWhiteSpace(adminConn))
    {
        Console.Error.WriteLine($"PINNACLE_PG_ADMIN_CONN, PINNACLE_SETUP_ADMIN_USER, and strong PINNACLE_SETUP_ADMIN_PASS are required ({(string.IsNullOrWhiteSpace(cliPassErr) ? "missing user or DB connection" : cliPassErr)}).");
        return;
    }

    var totp = GetCfg("PINNACLE_SETUP_ADMIN_TOTP")?.Trim();
    if (string.IsNullOrWhiteSpace(totp))
    {
        totp = PlatformAdminAuthenticator.GenerateTotpSecretBase32();
    }

    var (hash, salt) = PlatformAdminAuthenticator.HashPassword(admPass!);
    await using var conn = new NpgsqlConnection(adminConn);
    await conn.OpenAsync();
    await using var cmd = new NpgsqlCommand(
        @"INSERT INTO control_admin.platform_admins
          (admin_id, username, display_name, password_hash, password_salt, mfa_required, totp_secret_base32, is_active, is_bootstrap_admin)
          VALUES (@id, @u, 'Platform Super Admin', @h, @s, TRUE, @totp, TRUE, FALSE)
          ON CONFLICT (username) DO UPDATE SET
              password_hash = EXCLUDED.password_hash,
              password_salt = EXCLUDED.password_salt,
              totp_secret_base32 = EXCLUDED.totp_secret_base32,
              is_active = TRUE;",
        conn);
    cmd.Parameters.AddWithValue("id", Guid.NewGuid());
    cmd.Parameters.AddWithValue("u", admUser);
    cmd.Parameters.AddWithValue("h", hash);
    cmd.Parameters.AddWithValue("s", salt);
    cmd.Parameters.AddWithValue("totp", totp);
    await cmd.ExecuteNonQueryAsync();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        username = admUser,
        totpSecretBase32 = totp,
        otpauthUri = $"otpauth://totp/PINNACLE-Ops:{Uri.EscapeDataString(admUser)}?secret={totp}&issuer=PINNACLE-Ops"
    }));
    return;
}

if (args.Contains("--sync-checksums", StringComparer.OrdinalIgnoreCase))
{
    var manifestPath = Environment.GetEnvironmentVariable("PINNACLE_MANIFEST_FILE");
    if (string.IsNullOrWhiteSpace(adminConn) || string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
    {
        Console.Error.WriteLine("PINNACLE_PG_ADMIN_CONN and existing PINNACLE_MANIFEST_FILE are required for --sync-checksums.");
        return;
    }

    using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    if (doc.RootElement.TryGetProperty("artifacts", out var artifacts) && artifacts.ValueKind == JsonValueKind.Array)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        var updated = 0;
        foreach (var item in artifacts.EnumerateArray())
        {
            var fn = item.TryGetProperty("fileName", out var fnProp) ? fnProp.GetString() : null;
            var sha = item.TryGetProperty("sha256", out var shaProp) ? shaProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(fn) || string.IsNullOrWhiteSpace(sha)) continue;

            await using var cmd = new NpgsqlCommand(
                "UPDATE public.software_releases_catalog SET sha256_hex = @sha, updated_at_utc = NOW() WHERE file_name = @fn;",
                conn);
            cmd.Parameters.AddWithValue("sha", sha);
            cmd.Parameters.AddWithValue("fn", fn);
            updated += await cmd.ExecuteNonQueryAsync();
        }
        Console.WriteLine(JsonSerializer.Serialize(new { syncedArtifacts = updated }));
    }
    return;
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = ControlPlaneJwtService.Issuer,
            ValidateAudience = true,
            ValidAudiences = new[]
            {
                ControlPlaneJwtService.TenantOwnerAudience,
                ControlPlaneJwtService.PlatformAdminAudience
            },
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = jwtService.ValidationKey,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("TenantOwner", policy =>
        policy.RequireAuthenticatedUser()
              .RequireClaim("aud", ControlPlaneJwtService.TenantOwnerAudience)
              .RequireClaim("tenant_id")
              .RequireRole("Owner"));

    options.AddPolicy("PlatformAdmin", policy =>
        policy.RequireAuthenticatedUser()
              .RequireClaim("aud", ControlPlaneJwtService.PlatformAdminAudience)
              .RequireRole("PlatformAdmin"));
});

var app = builder.Build();

app.Use(async (ctx, next) =>
{
    foreach (var kv in NetworkBoundaryPolicy.BuildSecurityHeaders(
        ctx.Request.IsHttps,
        ctx.Request.Path.StartsWithSegments("/api/v1/admin"),
        ctx.Request.Path.StartsWithSegments("/api")))
    {
        ctx.Response.Headers[kv.Key] = kv.Value;
    }

    if (ctx.Request.ContentLength is > MaxControlPlaneBodyBytes)
    {
        ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        await ctx.Response.WriteAsJsonAsync(new { error = "PAYLOAD_TOO_LARGE" }, ctx.RequestAborted);
        return;
    }

    await next();
});

app.UseForwardedHeaders();
app.UseResponseCompression();
app.UseCors();
app.UseRateLimiter();

// Hard Zone Isolation & IP Allowlist Enforcement on all Admin API routes
app.Use(async (ctx, next) =>
{
    var zone = ctx.Request.Headers["X-Pinnacle-Zone"].FirstOrDefault();
    if (ctx.Request.Path.StartsWithSegments("/api/v1/admin"))
    {
        if (string.Equals(zone, "public-client", StringComparison.OrdinalIgnoreCase) || ctx.Connection.LocalPort == 5000)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string[] dbIps = [];
        try
        {
            var dbFactory = ctx.RequestServices.GetRequiredService<TenantDbSessionFactory>();
            await using var conn = await dbFactory.OpenAdminCatalogConnectionAsync(ctx.RequestAborted);
            await using var ipCmd = new NpgsqlCommand("SELECT admin_ip_allowlist FROM control_admin.platform_settings WHERE settings_id = 1;", conn);
            dbIps = (await ipCmd.ExecuteScalarAsync(ctx.RequestAborted)) as string[] ?? [];
        }
        catch { /* Fail closed in Production when IP allowlist missing */ }

        if (!SaasPlatformFlowEndpoints.IsAdminIpAllowed(ctx, dbIps, app.Environment, app.Configuration))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync("{\"error\":\"ADMIN_IP_NOT_ALLOWLISTED\",\"message\":\"Access denied by administrator IP allowlist policy.\"}", ctx.RequestAborted);
            return;
        }
    }

    await next();
});

var wwwrootDir = Path.Combine(AppContext.BaseDirectory, "wwwroot");
if (Directory.Exists(wwwrootDir))
{
    var provider = new PhysicalFileProvider(wwwrootDir);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
}

app.UseAuthentication();

// Reject forged tenant / cross-outlet header or query overrides on authenticated TenantOwner sessions
app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated == true
        && ctx.User.HasClaim("aud", ControlPlaneJwtService.TenantOwnerAudience))
    {
        var claimTenantRaw = ctx.User.FindFirstValue("tenant_id");
        if (Guid.TryParse(claimTenantRaw, out var claimTenantId) && claimTenantId != Guid.Empty)
        {
            foreach (var hdr in new[] { "X-Tenant-Id", "X-Tenant", "X-Pinnacle-Tenant-Id" })
            {
                var supplied = ctx.Request.Headers[hdr].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(supplied)
                    && (!Guid.TryParse(supplied.Trim(), out var parsedTid) || parsedTid != claimTenantId))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsJsonAsync(new { error = "FORGED_TENANT_IDENTIFIER", message = "Tenant identifier override does not match authenticated tenant context." }, ctx.RequestAborted);
                    return;
                }
            }

            if (ctx.Request.Query.TryGetValue("tenantId", out var qTidRaw)
                && !string.IsNullOrWhiteSpace(qTidRaw.FirstOrDefault())
                && (!Guid.TryParse(qTidRaw.FirstOrDefault()!.Trim(), out var qTid) || qTid != claimTenantId))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = "FORGED_TENANT_IDENTIFIER", message = "Query tenantId does not match authenticated tenant context." }, ctx.RequestAborted);
                return;
            }
        }

        var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(ctx.User);
        if (isOutletRestricted)
        {
            var hdrOutlet = ctx.Request.Headers["X-Outlet-Id"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(hdrOutlet)
                && (!Guid.TryParse(hdrOutlet.Trim(), out var parsedOid) || parsedOid != scopedOutletId))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = "CROSS_OUTLET_FORBIDDEN", message = "Outlet-scoped token cannot target another outlet." }, ctx.RequestAborted);
                return;
            }

            if (ctx.Request.Query.TryGetValue("outletId", out var qOidRaw)
                && !string.IsNullOrWhiteSpace(qOidRaw.FirstOrDefault())
                && (!Guid.TryParse(qOidRaw.FirstOrDefault()!.Trim(), out var qOid) || qOid != scopedOutletId))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = "CROSS_OUTLET_FORBIDDEN", message = "Outlet-scoped token cannot query another outlet." }, ctx.RequestAborted);
                return;
            }
        }
    }

    await next();
});

app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { service = "Pinnacle.ControlPlane", status = "healthy" }));

// Public Onboarding Catalogs (Zero PII, Zero Operational Data)
app.MapGet("/api/v1/catalog/jurisdictions", async (TenantDbSessionFactory db, CancellationToken ct) =>
{
    await using var conn = await db.OpenCatalogReadSessionAsync(ct);
    await using var cmd = new NpgsqlCommand(
        "SELECT pack_id, version, country_code, display_name, currency_code, privacy_regime, food_safety_label FROM public.jurisdiction_packs WHERE is_active = TRUE ORDER BY pack_id;",
        conn);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var items = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        items.Add(new
        {
            packId = reader.GetString(0),
            version = reader.GetString(1),
            countryCode = reader.GetString(2),
            displayName = reader.GetString(3),
            currencyCode = reader.GetString(4),
            privacyRegime = reader.GetString(5),
            foodSafetyLabel = reader.GetString(6)
        });
    }
    return Results.Ok(items);
});

app.MapGet("/api/v1/catalog/payment-providers", async (string? jurisdictionPackId, TenantDbSessionFactory db, CancellationToken ct) =>
{
    await using var conn = await db.OpenCatalogReadSessionAsync(ct);
    var sql = string.IsNullOrWhiteSpace(jurisdictionPackId)
        ? "SELECT provider_id, display_name, supported_jurisdictions, supported_modes, api_docs_url, driver_type, requires_online_relay, compliance_notes FROM public.payment_provider_catalog WHERE is_active = TRUE ORDER BY provider_id;"
        : "SELECT provider_id, display_name, supported_jurisdictions, supported_modes, api_docs_url, driver_type, requires_online_relay, compliance_notes FROM public.payment_provider_catalog WHERE is_active = TRUE AND @pack = ANY(supported_jurisdictions) ORDER BY provider_id;";
    await using var cmd = new NpgsqlCommand(sql, conn);
    if (!string.IsNullOrWhiteSpace(jurisdictionPackId))
    {
        cmd.Parameters.AddWithValue("pack", jurisdictionPackId.Trim());
    }

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var items = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        items.Add(new
        {
            providerId = reader.GetString(0),
            displayName = reader.GetString(1),
            supportedJurisdictions = reader.GetFieldValue<string[]>(2),
            supportedModes = reader.GetFieldValue<string[]>(3),
            apiDocsUrl = reader.GetString(4),
            driverType = reader.GetString(5),
            requiresOnlineRelay = reader.GetBoolean(6),
            complianceNotes = reader.GetString(7)
        });
    }
    return Results.Ok(items);
});

app.MapGet("/api/v1/catalog/aggregators", async (string? jurisdictionPackId, TenantDbSessionFactory db, CancellationToken ct) =>
{
    await using var conn = await db.OpenCatalogReadSessionAsync(ct);
    var sql = string.IsNullOrWhiteSpace(jurisdictionPackId)
        ? "SELECT aggregator_id, display_name, supported_jurisdictions, api_docs_url, adapter_type FROM public.aggregator_catalog WHERE is_active = TRUE ORDER BY aggregator_id;"
        : "SELECT aggregator_id, display_name, supported_jurisdictions, api_docs_url, adapter_type FROM public.aggregator_catalog WHERE is_active = TRUE AND @pack = ANY(supported_jurisdictions) ORDER BY aggregator_id;";
    await using var cmd = new NpgsqlCommand(sql, conn);
    if (!string.IsNullOrWhiteSpace(jurisdictionPackId))
    {
        cmd.Parameters.AddWithValue("pack", jurisdictionPackId.Trim());
    }

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var items = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        items.Add(new
        {
            aggregatorId = reader.GetString(0),
            displayName = reader.GetString(1),
            supportedJurisdictions = reader.GetFieldValue<string[]>(2),
            apiDocsUrl = reader.GetString(3),
            adapterType = reader.GetString(4)
        });
    }
    return Results.Ok(items);
});

// Tenant Signup — Mandatory explicit Location & Compliance Pack Selection
app.MapPost("/api/v1/onboarding/signup", async (
    TenantSignupRequest req,
    TenantDbSessionFactory db,
    ControlPlaneJwtService jwt,
    CancellationToken ct) =>
{
    var validation = SignupComplianceValidator.ValidateOnboarding(
        req.LegalName,
        req.BrandName,
        req.CountryCode,
        req.StateOrRegion,
        req.JurisdictionPackId,
        req.ComplianceAccepted);

    if (!validation.IsValid)
    {
        return Results.BadRequest(new { error = validation.ErrorCode, message = validation.Message });
    }

    var tenantId = Guid.NewGuid();
    var outletId = Guid.NewGuid();
    var packId = req.JurisdictionPackId!.Trim().ToUpperInvariant();
    var country = req.CountryCode!.Trim().ToUpperInvariant();

    await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

    // Verify selected jurisdiction pack exists & is active
    await using (var packCmd = new NpgsqlCommand(
        "SELECT 1 FROM public.jurisdiction_packs WHERE pack_id = @pid AND is_active = TRUE;",
        session.Connection,
        session.Transaction))
    {
        packCmd.Parameters.AddWithValue("pid", packId);
        if (await packCmd.ExecuteScalarAsync(ct) is null)
        {
            return Results.BadRequest(new { error = "UNKNOWN_JURISDICTION_PACK", message = "Selected jurisdiction pack does not exist." });
        }
    }

    await using (var insertTenant = new NpgsqlCommand(
        @"INSERT INTO public.tenants
          (tenant_id, legal_name, brand_name, country_code, state_or_region, jurisdiction_pack_id, compliance_accepted_at_utc, data_boundary_mode)
          VALUES (@tid, @legal, @brand, @country, @region, @pack, NOW(), 'MODE_A');",
        session.Connection,
        session.Transaction))
    {
        insertTenant.Parameters.AddWithValue("tid", tenantId);
        insertTenant.Parameters.AddWithValue("legal", req.LegalName!.Trim());
        insertTenant.Parameters.AddWithValue("brand", req.BrandName!.Trim());
        insertTenant.Parameters.AddWithValue("country", country);
        insertTenant.Parameters.AddWithValue("region", req.StateOrRegion!.Trim());
        insertTenant.Parameters.AddWithValue("pack", packId);
        await insertTenant.ExecuteNonQueryAsync(ct);
    }

    await using (var insertOutlet = new NpgsqlCommand(
        @"INSERT INTO public.outlets
          (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, tax_registration_ref, food_safety_license_ref, pos_profile)
          VALUES (@oid, @tid, @code, @name, @country, @region, @pack, @taxRef, @fssaiRef, @posProfile);",
        session.Connection,
        session.Transaction))
    {
        insertOutlet.Parameters.AddWithValue("oid", outletId);
        insertOutlet.Parameters.AddWithValue("tid", tenantId);
        insertOutlet.Parameters.AddWithValue("code", string.IsNullOrWhiteSpace(req.PrimaryOutletCode) ? "OUTLET-001" : req.PrimaryOutletCode.Trim());
        insertOutlet.Parameters.AddWithValue("name", string.IsNullOrWhiteSpace(req.PrimaryOutletName) ? req.BrandName!.Trim() : req.PrimaryOutletName.Trim());
        insertOutlet.Parameters.AddWithValue("country", country);
        insertOutlet.Parameters.AddWithValue("region", req.StateOrRegion!.Trim());
        insertOutlet.Parameters.AddWithValue("pack", packId);
        insertOutlet.Parameters.AddWithValue("taxRef", (object?)req.TaxRegistrationRef ?? DBNull.Value);
        insertOutlet.Parameters.AddWithValue("fssaiRef", (object?)req.FoodSafetyLicenseRef ?? DBNull.Value);
        insertOutlet.Parameters.AddWithValue("posProfile", string.IsNullOrWhiteSpace(req.PosProfile) ? "FULL_DINE_IN_TABLE" : req.PosProfile.Trim().ToUpperInvariant());
        await insertOutlet.ExecuteNonQueryAsync(ct);
    }

    await session.CommitAsync(ct);

    var token = jwt.IssueTenantOwnerToken(tenantId, outletId, packId);
    return Results.Created($"/api/v1/tenants/me/outlets/{outletId}", new
    {
        tenantId,
        primaryOutletId = outletId,
        jurisdictionPackId = packId,
        dataBoundaryMode = "MODE_A",
        accessToken = token
    });
});

// Tenant-Scoped Endpoints (JWT tenant_id + PostgreSQL FORCE RLS)
app.MapGet("/api/v1/tenants/me/outlets", async (ClaimsPrincipal user, TenantDbSessionFactory db, CancellationToken ct) =>
{
    var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
    var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
    await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
    var sql = isOutletRestricted
        ? "SELECT outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, status FROM public.outlets WHERE outlet_id = @oid ORDER BY created_at_utc;"
        : "SELECT outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, status FROM public.outlets ORDER BY created_at_utc;";
    await using var cmd = new NpgsqlCommand(
        sql,
        session.Connection,
        session.Transaction);
    if (isOutletRestricted)
    {
        cmd.Parameters.AddWithValue("oid", scopedOutletId);
    }

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var outlets = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        outlets.Add(new
        {
            outletId = reader.GetGuid(0),
            tenantId = reader.GetGuid(1),
            outletCode = reader.GetString(2),
            displayName = reader.GetString(3),
            countryCode = reader.GetString(4),
            stateOrRegion = reader.GetString(5),
            jurisdictionPackId = reader.GetString(6),
            status = reader.GetString(7)
        });
    }

    return Results.Ok(outlets);
}).RequireAuthorization("TenantOwner");

app.MapGet("/api/v1/tenants/me/outlets/{outletId:guid}", async (Guid outletId, ClaimsPrincipal user, TenantDbSessionFactory db, CancellationToken ct) =>
{
    var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
    var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
    if (isOutletRestricted && scopedOutletId != outletId)
    {
        return Results.Json(new { error = "CROSS_OUTLET_FORBIDDEN" }, statusCode: StatusCodes.Status403Forbidden);
    }

    await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
    await using var cmd = new NpgsqlCommand(
        "SELECT outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, status FROM public.outlets WHERE outlet_id = @oid;",
        session.Connection,
        session.Transaction);
    cmd.Parameters.AddWithValue("oid", outletId);

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    if (!await reader.ReadAsync(ct))
    {
        return Results.NotFound(new { error = "OUTLET_NOT_FOUND_OR_FORBIDDEN" });
    }

    return Results.Ok(new
    {
        outletId = reader.GetGuid(0),
        tenantId = reader.GetGuid(1),
        outletCode = reader.GetString(2),
        displayName = reader.GetString(3),
        countryCode = reader.GetString(4),
        stateOrRegion = reader.GetString(5),
        jurisdictionPackId = reader.GetString(6),
        status = reader.GetString(7)
    });
}).RequireAuthorization("TenantOwner");

app.MapPost("/api/v1/tenants/me/outlets/{outletId:guid}/payment-providers", async (
    Guid outletId,
    ConfigurePaymentProviderRequest req,
    ClaimsPrincipal user,
    TenantDbSessionFactory db,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.ProviderId) || string.IsNullOrWhiteSpace(req.PaymentMode))
    {
        return Results.BadRequest(new { error = "PROVIDER_AND_MODE_REQUIRED" });
    }

    var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
    var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
    if (isOutletRestricted && scopedOutletId != outletId)
    {
        return Results.Json(new { error = "CROSS_OUTLET_FORBIDDEN" }, statusCode: StatusCodes.Status403Forbidden);
    }

    await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

    string? outletPackId = null;
    await using (var outletCmd = new NpgsqlCommand(
        "SELECT jurisdiction_pack_id FROM public.outlets WHERE outlet_id = @oid;",
        session.Connection,
        session.Transaction))
    {
        outletCmd.Parameters.AddWithValue("oid", outletId);
        outletPackId = (await outletCmd.ExecuteScalarAsync(ct)) as string;
    }

    if (outletPackId is null)
    {
        return Results.NotFound(new { error = "OUTLET_NOT_FOUND_OR_FORBIDDEN" });
    }

    // Validate provider exists and complies with the outlet's jurisdiction pack
    await using (var catCmd = new NpgsqlCommand(
        "SELECT 1 FROM public.payment_provider_catalog WHERE provider_id = @pid AND is_active = TRUE AND @pack = ANY(supported_jurisdictions) AND @mode = ANY(supported_modes);",
        session.Connection,
        session.Transaction))
    {
        catCmd.Parameters.AddWithValue("pid", req.ProviderId.Trim().ToUpperInvariant());
        catCmd.Parameters.AddWithValue("pack", outletPackId);
        catCmd.Parameters.AddWithValue("mode", req.PaymentMode.Trim().ToUpperInvariant());
        if (await catCmd.ExecuteScalarAsync(ct) is null)
        {
            return Results.BadRequest(new { error = "PROVIDER_NOT_ELIGIBLE_FOR_JURISDICTION_OR_MODE" });
        }
    }

    var configId = Guid.NewGuid();
    await using (var upsert = new NpgsqlCommand(
        @"INSERT INTO public.outlet_payment_configs
          (config_id, tenant_id, outlet_id, provider_id, payment_mode, merchant_ref_masked, is_enabled)
          VALUES (@cid, @tid, @oid, @pid, @mode, @mref, @enabled)
          ON CONFLICT (outlet_id, provider_id, payment_mode)
          DO UPDATE SET merchant_ref_masked = EXCLUDED.merchant_ref_masked, is_enabled = EXCLUDED.is_enabled, updated_at_utc = NOW();",
        session.Connection,
        session.Transaction))
    {
        upsert.Parameters.AddWithValue("cid", configId);
        upsert.Parameters.AddWithValue("tid", tenantId);
        upsert.Parameters.AddWithValue("oid", outletId);
        upsert.Parameters.AddWithValue("pid", req.ProviderId.Trim().ToUpperInvariant());
        upsert.Parameters.AddWithValue("mode", req.PaymentMode.Trim().ToUpperInvariant());
        upsert.Parameters.AddWithValue("mref", string.IsNullOrWhiteSpace(req.MerchantRefMasked) ? "UNSPECIFIED" : req.MerchantRefMasked.Trim());
        upsert.Parameters.AddWithValue("enabled", req.IsEnabled);
        await upsert.ExecuteNonQueryAsync(ct);
    }

    await session.CommitAsync(ct);
    return Results.Ok(new { configId, outletId, providerId = req.ProviderId.Trim().ToUpperInvariant(), paymentMode = req.PaymentMode.Trim().ToUpperInvariant(), isEnabled = req.IsEnabled });
}).RequireAuthorization("TenantOwner");

// Platform Admin Only: Register new payment providers dynamically by region & compliance
app.MapPost("/api/v1/admin/payment-providers", async (
    RegisterPaymentProviderRequest req,
    TenantDbSessionFactory db,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.ProviderId) || string.IsNullOrWhiteSpace(req.ApiDocsUrl) || req.SupportedJurisdictions.Length == 0 || req.SupportedModes.Length == 0)
    {
        return Results.BadRequest(new { error = "INVALID_PAYMENT_PROVIDER_SPEC" });
    }

    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
    await using var cmd = new NpgsqlCommand(
        @"INSERT INTO public.payment_provider_catalog
          (provider_id, display_name, supported_jurisdictions, supported_modes, api_docs_url, driver_type, requires_online_relay, compliance_notes)
          VALUES (@pid, @name, @jurs, @modes, @docs, @driver, @relay, @notes)
          ON CONFLICT (provider_id) DO UPDATE SET
            display_name = EXCLUDED.display_name,
            supported_jurisdictions = EXCLUDED.supported_jurisdictions,
            supported_modes = EXCLUDED.supported_modes,
            api_docs_url = EXCLUDED.api_docs_url,
            driver_type = EXCLUDED.driver_type,
            requires_online_relay = EXCLUDED.requires_online_relay,
            compliance_notes = EXCLUDED.compliance_notes,
            is_active = TRUE;",
        conn);

    cmd.Parameters.AddWithValue("pid", req.ProviderId.Trim().ToUpperInvariant());
    cmd.Parameters.AddWithValue("name", req.DisplayName.Trim());
    cmd.Parameters.AddWithValue("jurs", req.SupportedJurisdictions);
    cmd.Parameters.AddWithValue("modes", req.SupportedModes);
    cmd.Parameters.AddWithValue("docs", req.ApiDocsUrl.Trim());
    cmd.Parameters.AddWithValue("driver", req.DriverType.Trim());
    cmd.Parameters.AddWithValue("relay", req.RequiresOnlineRelay);
    cmd.Parameters.AddWithValue("notes", req.ComplianceNotes.Trim());
    await cmd.ExecuteNonQueryAsync(ct);

    return Results.Ok(new { providerId = req.ProviderId.Trim().ToUpperInvariant(), status = "REGISTERED" });
}).RequireAuthorization("PlatformAdmin");

// Platform Admin MFA-Ready Auth (physically isolated control_admin.platform_admins, IP allowlist & short session timeout)
app.MapPost("/api/v1/admin/auth/login", async (
    PlatformAdminLoginRequest req,
    HttpContext httpCtx,
    TenantDbSessionFactory db,
    ControlPlaneJwtService jwt,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
    {
        return Results.Unauthorized();
    }

    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);

    var sessionTimeoutMinutes = 20;
    string[] ipAllowlist = [];
    try
    {
        await using var setCmd = new NpgsqlCommand(
            "SELECT session_timeout_minutes, admin_ip_allowlist FROM control_admin.platform_settings WHERE settings_id = 1;",
            conn);
        await using var sr = await setCmd.ExecuteReaderAsync(ct);
        if (await sr.ReadAsync(ct))
        {
            sessionTimeoutMinutes = sr.GetInt32(0);
            ipAllowlist = sr.GetFieldValue<string[]>(1);
        }
    }
    catch { /* Default security settings if not yet migrated */ }

    if (!SaasPlatformFlowEndpoints.IsAdminIpAllowed(httpCtx, ipAllowlist, app.Environment, app.Configuration))
    {
        return Results.Json(new { error = "ADMIN_IP_NOT_ALLOWLISTED" }, statusCode: StatusCodes.Status403Forbidden);
    }

    await using var cmd = new NpgsqlCommand(
        "SELECT admin_id, password_hash, password_salt, mfa_required, totp_secret_base32, is_active FROM control_admin.platform_admins WHERE username = @u;",
        conn);
    cmd.Parameters.AddWithValue("u", req.Username.Trim());

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    if (!await reader.ReadAsync(ct))
    {
        return Results.Unauthorized();
    }

    var adminId = reader.GetGuid(0);
    var hash = reader.GetString(1);
    var salt = reader.GetString(2);
    var mfaRequired = reader.GetBoolean(3);
    var totpSecret = reader.GetString(4);
    var isActive = reader.GetBoolean(5);

    if (!isActive || !PlatformAdminAuthenticator.VerifyPassword(req.Password, hash, salt))
    {
        return Results.Unauthorized();
    }

    var enforceMfa = mfaRequired && !SaasPlatformFlowEndpoints.IsLocalAdminTotpDisabled(httpCtx, app.Configuration);
    if (enforceMfa && !PlatformAdminAuthenticator.VerifyTotpCode(totpSecret, req.TotpCode, DateTimeOffset.UtcNow))
    {
        return Results.Json(new { error = "MFA_TOTP_REQUIRED_OR_INVALID" }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var token = jwt.IssuePlatformAdminToken(adminId, req.Username.Trim(), TimeSpan.FromMinutes(sessionTimeoutMinutes));
    return Results.Ok(new { adminId, username = req.Username.Trim(), accessToken = token, sessionTimeoutMinutes });
});

// Platform Admin: Tenant Metadata & Licensing Control List (Zero restaurant operational data / Zero PII)
app.MapGet("/api/v1/admin/tenants", async (TenantDbSessionFactory db, CancellationToken ct) =>
{
    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
    await using var cmd = new NpgsqlCommand(
        @"SELECT t.tenant_id, t.legal_name, t.brand_name, t.country_code, t.state_or_region, t.jurisdiction_pack_id, t.data_boundary_mode,
                 COALESCE(oc.cnt, 0) AS outlet_count,
                 t.created_at_utc, t.license_status, t.revocation_reason,
                 po.outlet_id AS primary_outlet_id,
                 COALESCE(po.pos_profile, 'FULL_DINE_IN_TABLE') AS pos_profile,
                 lb.payload_text AS latest_bundle,
                 lb.valid_until_utc,
                 oa.username AS owner_username,
                 COALESCE(spc.business_profile, 'FULL_DINING') AS business_profile,
                 COALESCE(spc.config_version, 1) AS config_version
          FROM public.tenants t
          LEFT JOIN LATERAL (SELECT COUNT(*)::int AS cnt FROM public.outlets o WHERE o.tenant_id = t.tenant_id) oc ON TRUE
          LEFT JOIN LATERAL (SELECT o.outlet_id, o.pos_profile FROM public.outlets o WHERE o.tenant_id = t.tenant_id ORDER BY o.created_at_utc LIMIT 1) po ON TRUE
          LEFT JOIN LATERAL (SELECT b.payload_json::text AS payload_text, b.valid_until_utc FROM public.entitlement_bundles b WHERE b.tenant_id = t.tenant_id ORDER BY b.issued_at_utc DESC LIMIT 1) lb ON TRUE
          LEFT JOIN LATERAL (SELECT a.username FROM public.tenant_owner_accounts a WHERE a.tenant_id = t.tenant_id ORDER BY a.created_at_utc LIMIT 1) oa ON TRUE
          LEFT JOIN public.store_profile_config spc ON spc.outlet_id = po.outlet_id
          ORDER BY t.created_at_utc DESC;",
        conn);

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var list = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        string[] enabledModules = [];
        if (!reader.IsDBNull(13))
        {
            using var doc = JsonDocument.Parse(reader.GetString(13));
            if (doc.RootElement.TryGetProperty("enabled_modules", out var mods))
            {
                enabledModules = mods.EnumerateArray().Select(x => x.GetString()!).ToArray();
            }
        }

        list.Add(new
        {
            tenantId = reader.GetGuid(0),
            legalName = reader.GetString(1),
            brandName = reader.GetString(2),
            countryCode = reader.GetString(3),
            stateOrRegion = reader.GetString(4),
            jurisdictionPackId = reader.GetString(5),
            dataBoundaryMode = reader.GetString(6),
            outletCount = reader.GetInt32(7),
            createdAtUtc = reader.GetDateTime(8),
            licenseStatus = reader.GetString(9),
            revocationReason = reader.IsDBNull(10) ? null : reader.GetString(10),
            primaryOutletId = reader.IsDBNull(11) ? Guid.Empty : reader.GetGuid(11),
            posProfile = reader.GetString(12),
            enabledModules,
            validUntilUtc = reader.IsDBNull(14) ? (DateTime?)null : reader.GetDateTime(14),
            ownerUsername = reader.IsDBNull(15) ? null : reader.GetString(15),
            businessProfile = reader.GetString(16),
            configVersion = reader.GetInt32(17)
        });
    }
    return Results.Ok(list);
}).RequireAuthorization("PlatformAdmin");

// Platform Admin: Issue Ed25519 Signed Entitlement Bundle with POS Edition & Feature Approvals
app.MapPost("/api/v1/admin/entitlements/issue", async (
    IssueEntitlementRequest req,
    TenantDbSessionFactory db,
    Ed25519KeyPair keys,
    CancellationToken ct) =>
{
    if (req.TenantId == Guid.Empty || req.OutletId == Guid.Empty || req.ValidDays <= 0 || req.GraceDays < 0)
    {
        return Results.BadRequest(new { error = "INVALID_ENTITLEMENT_REQUEST" });
    }

    await using var session = await db.OpenTenantSessionAsync(req.TenantId, ct);

    string? packId;
    await using (var outletCmd = new NpgsqlCommand(
        "SELECT jurisdiction_pack_id FROM public.outlets WHERE outlet_id = @oid;",
        session.Connection,
        session.Transaction))
    {
        outletCmd.Parameters.AddWithValue("oid", req.OutletId);
        packId = (await outletCmd.ExecuteScalarAsync(ct)) as string;
    }

    if (packId is null)
    {
        return Results.NotFound(new { error = "OUTLET_NOT_FOUND" });
    }

    var posProfile = string.IsNullOrWhiteSpace(req.PosProfile) ? "FULL_DINE_IN_TABLE" : req.PosProfile.Trim().ToUpperInvariant();
    var offlineMaxDays = req.OfflineMaxDays is > 0 ? req.OfflineMaxDays.Value : 7;

    await using (var upTenant = new NpgsqlCommand(
        "UPDATE public.tenants SET license_status = 'ACTIVE', revoked_at_utc = NULL, revocation_reason = NULL WHERE tenant_id = @tid;",
        session.Connection, session.Transaction))
    {
        upTenant.Parameters.AddWithValue("tid", req.TenantId);
        await upTenant.ExecuteNonQueryAsync(ct);
    }

    await using (var upOutlet = new NpgsqlCommand(
        "UPDATE public.outlets SET pos_profile = @pos WHERE outlet_id = @oid;",
        session.Connection, session.Transaction))
    {
        upOutlet.Parameters.AddWithValue("pos", posProfile);
        upOutlet.Parameters.AddWithValue("oid", req.OutletId);
        await upOutlet.ExecuteNonQueryAsync(ct);
    }

    var now = DateTimeOffset.UtcNow;
    var bundleId = Guid.NewGuid();
    var payload = new EntitlementPayload(
        bundleId,
        req.TenantId,
        req.OutletId,
        packId,
        req.EnabledModules,
        req.RoleDeviceLimits,
        now,
        now.AddDays(req.ValidDays),
        now.AddDays(req.ValidDays + req.GraceDays),
        "ed25519-control-k1",
        posProfile,
        offlineMaxDays);

    var signed = Ed25519LicenseAuthority.SignBundle(payload, keys.PrivateKey32);
    var canonicalJson = System.Text.Encoding.UTF8.GetString(payload.ToCanonicalUtf8Bytes());

    await using (var ins = new NpgsqlCommand(
        @"INSERT INTO public.entitlement_bundles
          (bundle_id, tenant_id, outlet_id, payload_json, ed25519_signature, issued_at_utc, valid_until_utc, pos_profile, offline_max_days, is_revoked)
          VALUES (@bid, @tid, @oid, @json::jsonb, @sig, @issued, @valid, @pos, @offDays, FALSE);",
        session.Connection,
        session.Transaction))
    {
        ins.Parameters.AddWithValue("bid", bundleId);
        ins.Parameters.AddWithValue("tid", req.TenantId);
        ins.Parameters.AddWithValue("oid", req.OutletId);
        ins.Parameters.AddWithValue("json", canonicalJson);
        ins.Parameters.AddWithValue("sig", signed.SignatureBase64);
        ins.Parameters.AddWithValue("issued", payload.IssuedAtUtc.UtcDateTime);
        ins.Parameters.AddWithValue("valid", payload.ValidUntilUtc.UtcDateTime);
        ins.Parameters.AddWithValue("pos", posProfile);
        ins.Parameters.AddWithValue("offDays", offlineMaxDays);
        await ins.ExecuteNonQueryAsync(ct);
    }

    await session.CommitAsync(ct);

    return Results.Ok(new
    {
        bundleId,
        tenantId = req.TenantId,
        outletId = req.OutletId,
        jurisdictionPackId = packId,
        posProfile,
        offlineMaxDays,
        licenseStatus = "ACTIVE",
        publicKeyBase64 = Convert.ToBase64String(keys.PublicKey32),
        signedBundle = signed
    });
}).RequireAuthorization("PlatformAdmin");

// Anonymized License Heartbeat Ingestion & Platform Admin Health Monitor
app.MapPost("/api/v1/heartbeats", async (
    LicenseHeartbeatRequest req,
    ClaimsPrincipal user,
    TenantDbSessionFactory db,
    CancellationToken ct) =>
{
    var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
    await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
    var outletAccess = await TenantDbSessionFactory.CheckOutletAccessAsync(session, user, tenantId, req.OutletId, ct);
    if (!outletAccess.Allowed)
    {
        return Results.Json(new { error = outletAccess.ErrorCode }, statusCode: outletAccess.StatusCode);
    }

    await using var cmd = new NpgsqlCommand(
        @"INSERT INTO public.license_heartbeats (heartbeat_id, tenant_id, outlet_id, app_version, data_boundary_mode)
          VALUES (@hid, @tid, @oid, @ver, @mode);",
        session.Connection,
        session.Transaction);
    cmd.Parameters.AddWithValue("hid", Guid.NewGuid());
    cmd.Parameters.AddWithValue("tid", tenantId);
    cmd.Parameters.AddWithValue("oid", req.OutletId);
    cmd.Parameters.AddWithValue("ver", req.AppVersion.Trim());
    cmd.Parameters.AddWithValue("mode", req.DataBoundaryMode.Trim());
    await cmd.ExecuteNonQueryAsync(ct);
    await session.CommitAsync(ct);
    return Results.Accepted();
}).RequireAuthorization("TenantOwner");

app.MapGet("/api/v1/admin/heartbeats", async (TenantDbSessionFactory db, CancellationToken ct) =>
{
    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
    await using var cmd = new NpgsqlCommand(
        "SELECT heartbeat_id, tenant_id, outlet_id, app_version, data_boundary_mode, received_at_utc FROM public.license_heartbeats ORDER BY received_at_utc DESC LIMIT 100;",
        conn);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var items = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        items.Add(new
        {
            heartbeatId = reader.GetGuid(0),
            tenantId = reader.GetGuid(1),
            outletId = reader.GetGuid(2),
            appVersion = reader.GetString(3),
            dataBoundaryMode = reader.GetString(4),
            receivedAtUtc = reader.GetDateTime(5)
        });
    }
    return Results.Ok(items);
}).RequireAuthorization("PlatformAdmin");

// Aggregated per-tenant heartbeat activity for the Ops Console usage charts (anonymized: no sales data).
app.MapGet("/api/v1/admin/tenant-usage", async (int? days, TenantDbSessionFactory db, CancellationToken ct) =>
{
    var windowDays = Math.Clamp(days ?? 14, 1, 90);
    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);

    var daily = new List<object>();
    await using (var cmd = new NpgsqlCommand(
        @"SELECT tenant_id, (received_at_utc AT TIME ZONE 'UTC')::date AS day, COUNT(*)::int, COUNT(DISTINCT outlet_id)::int
          FROM public.license_heartbeats
          WHERE received_at_utc >= NOW() - make_interval(days => @days)
          GROUP BY tenant_id, day
          ORDER BY day;",
        conn))
    {
        cmd.Parameters.AddWithValue("days", windowDays);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            daily.Add(new
            {
                tenantId = reader.GetGuid(0),
                day = reader.GetDateTime(1).ToString("yyyy-MM-dd"),
                heartbeats = reader.GetInt32(2),
                activeOutlets = reader.GetInt32(3)
            });
        }
    }

    var outlets = new List<object>();
    await using (var cmd = new NpgsqlCommand(
        @"SELECT DISTINCT ON (outlet_id) tenant_id, outlet_id, app_version, received_at_utc
          FROM public.license_heartbeats
          WHERE received_at_utc >= NOW() - INTERVAL '90 days'
          ORDER BY outlet_id, received_at_utc DESC;",
        conn))
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            outlets.Add(new
            {
                tenantId = reader.GetGuid(0),
                outletId = reader.GetGuid(1),
                appVersion = reader.GetString(2),
                lastSeenUtc = reader.GetDateTime(3)
            });
        }
    }

    return Results.Ok(new { windowDays, daily, outlets });
}).RequireAuthorization("PlatformAdmin");

// Signed OTA Release Artifacts
app.MapPost("/api/v1/admin/releases", async (
    PublishReleaseRequest req,
    TenantDbSessionFactory db,
    Ed25519KeyPair keys,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.Channel) || string.IsNullOrWhiteSpace(req.Platform) || string.IsNullOrWhiteSpace(req.Version) || string.IsNullOrWhiteSpace(req.Sha256Hex))
    {
        return Results.BadRequest(new { error = "INVALID_RELEASE_METADATA" });
    }

    var releaseId = Guid.NewGuid();
    var msgBytes = System.Text.Encoding.UTF8.GetBytes($"{req.Channel}|{req.Platform}|{req.Version}|{req.Sha256Hex}");
    var sigB64 = Convert.ToBase64String(Ed25519LicenseAuthority.SignBytes(msgBytes, keys.PrivateKey32));

    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
    await using var cmd = new NpgsqlCommand(
        @"INSERT INTO control_admin.release_artifacts (release_id, channel, platform, version, sha256_hex, ed25519_signature)
          VALUES (@id, @ch, @plat, @ver, @sha, @sig)
          ON CONFLICT (channel, platform, version) DO UPDATE SET sha256_hex = EXCLUDED.sha256_hex, ed25519_signature = EXCLUDED.ed25519_signature, published_at_utc = NOW();",
        conn);
    cmd.Parameters.AddWithValue("id", releaseId);
    cmd.Parameters.AddWithValue("ch", req.Channel.Trim());
    cmd.Parameters.AddWithValue("plat", req.Platform.Trim());
    cmd.Parameters.AddWithValue("ver", req.Version.Trim());
    cmd.Parameters.AddWithValue("sha", req.Sha256Hex.Trim());
    cmd.Parameters.AddWithValue("sig", sigB64);
    await cmd.ExecuteNonQueryAsync(ct);

    return Results.Ok(new { releaseId, req.Channel, req.Platform, req.Version, req.Sha256Hex, ed25519Signature = sigB64 });
}).RequireAuthorization("PlatformAdmin");

app.MapGet("/api/v1/admin/releases", async (TenantDbSessionFactory db, CancellationToken ct) =>
{
    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
    await using var cmd = new NpgsqlCommand(
        "SELECT release_id, channel, platform, version, sha256_hex, ed25519_signature, published_at_utc FROM control_admin.release_artifacts ORDER BY published_at_utc DESC;",
        conn);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    var items = new List<object>();
    while (await reader.ReadAsync(ct))
    {
        items.Add(new
        {
            releaseId = reader.GetGuid(0),
            channel = reader.GetString(1),
            platform = reader.GetString(2),
            version = reader.GetString(3),
            sha256Hex = reader.GetString(4),
            ed25519Signature = reader.GetString(5),
            publishedAtUtc = reader.GetDateTime(6)
        });
    }
    return Results.Ok(items);
}).RequireAuthorization("PlatformAdmin");

app.MapSaaSLicensingAndCloudOwnerRoutes();
app.MapSaasPlatformFlowRoutes();
app.MapStoreProfileConfigRoutes();
app.MapPortalAndOpsExtensionRoutes();

app.Run();

public sealed record PlatformAdminLoginRequest(string? Username, string? Password, string? TotpCode);

public sealed record IssueEntitlementRequest(
    Guid TenantId,
    Guid OutletId,
    IReadOnlyList<string> EnabledModules,
    IReadOnlyDictionary<StaffRole, int> RoleDeviceLimits,
    int ValidDays,
    int GraceDays,
    string? PosProfile = null,
    int? OfflineMaxDays = null);

public sealed record LicenseHeartbeatRequest(Guid OutletId, string AppVersion, string DataBoundaryMode);

public sealed record PublishReleaseRequest(string Channel, string Platform, string Version, string Sha256Hex);

public sealed record TenantSignupRequest(
    string? LegalName,
    string? BrandName,
    string? CountryCode,
    string? StateOrRegion,
    string? JurisdictionPackId,
    bool ComplianceAccepted,
    string? PrimaryOutletCode,
    string? PrimaryOutletName,
    string? TaxRegistrationRef,
    string? FoodSafetyLicenseRef,
    string? PosProfile = null);

public sealed record ConfigurePaymentProviderRequest(
    string? ProviderId,
    string? PaymentMode,
    string? MerchantRefMasked,
    bool IsEnabled = true);

public sealed record RegisterPaymentProviderRequest(
    string ProviderId,
    string DisplayName,
    string[] SupportedJurisdictions,
    string[] SupportedModes,
    string ApiDocsUrl,
    string DriverType,
    bool RequiresOnlineRelay,
    string ComplianceNotes);

public partial class Program;
