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
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Pinnacle.Hal.Contracts;

namespace Pinnacle.Hal.Payments;

public sealed record ExtendedTerminalSaleResult(
    bool Approved,
    string ProviderId,
    string GatewayReference,
    string? MaskedLast4,
    string StatusCode,
    string? DynamicQrPayload);

public interface IPaymentGatewayTransport
{
    Task<ExtendedTerminalSaleResult> SendSaleCommandAsync(
        string providerId,
        Guid transactionId,
        long amountMinor,
        string currencyCode,
        CancellationToken ct = default);
}

public sealed class SimulatedP2peGatewayTransport : IPaymentGatewayTransport
{
    public Task<ExtendedTerminalSaleResult> SendSaleCommandAsync(
        string providerId,
        Guid transactionId,
        long amountMinor,
        string currencyCode,
        CancellationToken ct = default)
    {
        if (amountMinor <= 0)
        {
            return Task.FromResult(new ExtendedTerminalSaleResult(false, providerId, string.Empty, null, "INVALID_AMOUNT", null));
        }

        var prefix = providerId switch
        {
            "PINE_LABS" => "PLUTUS",
            "RAZORPAY_POS" => "RZP",
            "PAYTM_POS" => "PTM",
            "STRIPE_TERMINAL" => "pi_term",
            _ => "GW"
        };
        var txnShort = transactionId.ToString("N")[..10].ToUpperInvariant();
        var maskedLast4 = (Math.Abs(transactionId.GetHashCode()) % 9000 + 1000).ToString(CultureInfo.InvariantCulture);
        var qr = providerId is "PINE_LABS" or "RAZORPAY_POS" or "PAYTM_POS"
            ? $"upi://pay?pa=merchant@{providerId.ToLowerInvariant()}&tr={prefix}-{txnShort}&am={amountMinor / 100.0m:0.00}&cu={currencyCode}"
            : null;

        return Task.FromResult(new ExtendedTerminalSaleResult(
            Approved: true,
            ProviderId: providerId,
            GatewayReference: $"{prefix}-{txnShort}",
            MaskedLast4: maskedLast4,
            StatusCode: "CAPTURED_P2PE",
            DynamicQrPayload: qr));
    }
}

/// <summary>
/// Fail-closed Production gateway transport that refuses synthetic card approvals when no real P2PE bridge is configured.
/// </summary>
public sealed class FailClosedProductionGatewayTransport : IPaymentGatewayTransport
{
    public Task<ExtendedTerminalSaleResult> SendSaleCommandAsync(
        string providerId,
        Guid transactionId,
        long amountMinor,
        string currencyCode,
        CancellationToken ct = default)
    {
        throw new InvalidOperationException(
            $"PAYMENT_GATEWAY_NOT_CONFIGURED: Live P2PE transport is required for '{providerId}' in Production. Configure PINNACLE_EDC_GATEWAY_URL or settle via MANUAL_DYNAMIC_UPI with verified provider webhook.");
    }
}

/// <summary>
/// Live HTTP P2PE bridge transport submitting terminal sale commands to an external gateway relay awaiting asynchronous webhook settlement.
/// </summary>
public sealed class HttpP2peGatewayTransport : IPaymentGatewayTransport
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string? _bearerToken;

    public HttpP2peGatewayTransport(Uri endpoint, string? bearerToken = null, HttpClient? httpClient = null)
    {
        _endpoint = endpoint;
        _bearerToken = bearerToken;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<ExtendedTerminalSaleResult> SendSaleCommandAsync(
        string providerId,
        Guid transactionId,
        long amountMinor,
        string currencyCode,
        CancellationToken ct = default)
    {
        if (amountMinor <= 0)
        {
            return new ExtendedTerminalSaleResult(false, providerId, string.Empty, null, "INVALID_AMOUNT", null);
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = JsonContent.Create(new { providerId, transactionId, amountMinor, currencyCode })
        };
        if (!string.IsNullOrWhiteSpace(_bearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearerToken);
        }

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<ExtendedTerminalSaleResult>(cancellationToken: ct)
            ?? throw new InvalidOperationException("P2PE gateway returned an empty response.");
        // Always require verified provider webhook callback or explicit reconciliation before marking settled
        return body with { Approved = false, MaskedLast4 = PciDataGuard.SanitizeMaskedLast4(body.MaskedLast4) };
    }
}

public static class PciDataGuard
{
    private static readonly Regex Last4OnlyRegex = new("^[0-9]{4}$", RegexOptions.Compiled);

    public static string? SanitizeMaskedLast4(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var trimmed = candidate.Trim();
        if (!Last4OnlyRegex.IsMatch(trimmed))
        {
            throw new InvalidOperationException("PCI_VIOLATION: Only exact 4-digit masked last-4 suffix may be stored.");
        }

        return trimmed;
    }

    public static void AssertNoUnmaskedPan(string payload)
    {
        var matches = Regex.Matches(payload, @"(?<![0-9A-Fa-f-])(?:4[0-9]{12}(?:[0-9]{3})?|5[1-5][0-9]{14}|3[47][0-9]{13}|6(?:011|5[0-9]{2})[0-9]{12})(?![0-9A-Fa-f-])");
        foreach (Match m in matches)
        {
            if (IsLuhnValid(m.Value))
            {
                throw new InvalidOperationException("PCI_VIOLATION_REJECTED: Unmasked card number detected outside P2PE boundary.");
            }
        }
    }

    private static bool IsLuhnValid(string digits)
    {
        var sum = 0;
        var alt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var n = digits[i] - '0';
            if (alt)
            {
                n *= 2;
                if (n > 9) n -= 9;
            }
            sum += n;
            alt = !alt;
        }
        return sum % 10 == 0;
    }
}

public sealed class ManualDynamicUpiDriver : IPaymentTerminalDriver
{
    private readonly string _merchantVpa;
    private readonly string _merchantDisplayName;

    public ManualDynamicUpiDriver(string merchantVpa, string merchantDisplayName)
    {
        _merchantVpa = merchantVpa;
        _merchantDisplayName = merchantDisplayName;
    }

    public string ProviderId => "MANUAL_DYNAMIC_UPI";

    public string BuildUpiDeepLink(Guid transactionId, long amountMinor, string currencyCode)
    {
        var amountMajor = (amountMinor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
        var tr = $"PIN-{transactionId.ToString("N")[..12].ToUpperInvariant()}";
        return $"upi://pay?pa={Uri.EscapeDataString(_merchantVpa)}&pn={Uri.EscapeDataString(_merchantDisplayName)}&tr={tr}&am={amountMajor}&cu={currencyCode}";
    }

    public Task<TerminalSaleResult> ProcessSaleAsync(TerminalSaleRequest request, CancellationToken ct = default)
    {
        var link = BuildUpiDeepLink(request.TransactionId, request.AmountMinor, request.CurrencyCode);
        return Task.FromResult(new TerminalSaleResult(
            Approved: true,
            GatewayReference: link,
            MaskedLast4: null,
            StatusCode: "DYNAMIC_UPI_READY",
            DynamicQrPayload: link));
    }
}

public abstract class DelegatedP2peTerminalDriver : IPaymentTerminalDriver
{
    private readonly IPaymentGatewayTransport _transport;

    protected DelegatedP2peTerminalDriver(IPaymentGatewayTransport transport) => _transport = transport;

    public abstract string ProviderId { get; }

    public async Task<TerminalSaleResult> ProcessSaleAsync(TerminalSaleRequest request, CancellationToken ct = default)
    {
        var res = await _transport.SendSaleCommandAsync(ProviderId, request.TransactionId, request.AmountMinor, request.CurrencyCode, ct);
        var safeLast4 = PciDataGuard.SanitizeMaskedLast4(res.MaskedLast4);
        PciDataGuard.AssertNoUnmaskedPan(res.GatewayReference);
        return new TerminalSaleResult(res.Approved, res.GatewayReference, safeLast4, res.StatusCode, res.DynamicQrPayload);
    }
}

public sealed class PineLabsTerminalDriver : DelegatedP2peTerminalDriver
{
    public PineLabsTerminalDriver(IPaymentGatewayTransport transport) : base(transport) { }
    public override string ProviderId => "PINE_LABS";
}

public sealed class RazorpayPosTerminalDriver : DelegatedP2peTerminalDriver
{
    public RazorpayPosTerminalDriver(IPaymentGatewayTransport transport) : base(transport) { }
    public override string ProviderId => "RAZORPAY_POS";
}

public sealed class PaytmPosTerminalDriver : DelegatedP2peTerminalDriver
{
    public PaytmPosTerminalDriver(IPaymentGatewayTransport transport) : base(transport) { }
    public override string ProviderId => "PAYTM_POS";
}

public sealed class StripeTerminalDriver : DelegatedP2peTerminalDriver
{
    public StripeTerminalDriver(IPaymentGatewayTransport transport) : base(transport) { }
    public override string ProviderId => "STRIPE_TERMINAL";
}

/// <summary>
/// Pluggable registry managing regional and compliance-certified payment drivers cleanly without core schema changes.
/// </summary>
public sealed class PaymentTerminalRegistry
{
    private readonly Dictionary<string, IPaymentTerminalDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);

    public PaymentTerminalRegistry Register(IPaymentTerminalDriver driver)
    {
        _drivers[driver.ProviderId] = driver;
        return this;
    }

    public IPaymentTerminalDriver Resolve(string providerId)
    {
        if (!_drivers.TryGetValue(providerId, out var driver))
        {
            throw new InvalidOperationException($"PAYMENT_PROVIDER_UNCONFIGURED: Driver '{providerId}' is not registered or enabled for this outlet.");
        }

        return driver;
    }

    public IReadOnlyCollection<string> RegisteredProviderIds => _drivers.Keys.ToArray();

    public static PaymentTerminalRegistry CreateDefaultWithTransport(
        string merchantVpa,
        string merchantDisplayName,
        IPaymentGatewayTransport? transport = null)
    {
        var t = transport ?? new SimulatedP2peGatewayTransport();
        return new PaymentTerminalRegistry()
            .Register(new ManualDynamicUpiDriver(merchantVpa, merchantDisplayName))
            .Register(new PineLabsTerminalDriver(t))
            .Register(new RazorpayPosTerminalDriver(t))
            .Register(new PaytmPosTerminalDriver(t))
            .Register(new StripeTerminalDriver(t));
    }

    public static PaymentTerminalRegistry CreateForEnvironment(
        string merchantVpa,
        string merchantDisplayName,
        bool isProduction,
        IPaymentGatewayTransport? liveTransport = null)
    {
        if (liveTransport is not null)
        {
            return CreateDefaultWithTransport(merchantVpa, merchantDisplayName, liveTransport);
        }

        var gatewayUrlRaw = Environment.GetEnvironmentVariable("PINNACLE_EDC_GATEWAY_URL");
        if (Uri.TryCreate(gatewayUrlRaw, UriKind.Absolute, out var gatewayUri)
            && (gatewayUri.Scheme == Uri.UriSchemeHttps || (!isProduction && gatewayUri.Scheme == Uri.UriSchemeHttp)))
        {
            var token = Environment.GetEnvironmentVariable("PINNACLE_EDC_GATEWAY_TOKEN");
            return CreateDefaultWithTransport(merchantVpa, merchantDisplayName, new HttpP2peGatewayTransport(gatewayUri, token));
        }

        IPaymentGatewayTransport effectiveTransport = isProduction
            ? new FailClosedProductionGatewayTransport()
            : new SimulatedP2peGatewayTransport();
        return CreateDefaultWithTransport(merchantVpa, merchantDisplayName, effectiveTransport);
    }
}
