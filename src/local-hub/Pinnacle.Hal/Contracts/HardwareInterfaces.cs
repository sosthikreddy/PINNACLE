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

namespace Pinnacle.Hal.Contracts;

public enum PrinterHealthStatus
{
    Ready = 0,
    Offline = 1,
    PaperOut = 2,
    CoverOpen = 3
}

public sealed record PrintLineItem(string NameGuestLang, string NameKitchenLang, int Quantity, string PriceDisplay, IReadOnlyList<string> Modifiers);

public sealed record ReceiptPrintDocument(
    Guid TicketId,
    string OutletLegalName,
    string TaxRegistrationLabel,
    string FoodSafetyLicenseLabel,
    string InvoiceNumber,
    string GuestLanguageCode,
    IReadOnlyList<PrintLineItem> Lines,
    string SubtotalDisplay,
    string TaxDisplay,
    string GrandTotalDisplay,
    string VerificationQrUrl,
    byte[]? ThermalLogoEscPosBin = null);

public sealed record KotPrintDocument(
    Guid TicketId,
    string StationName,
    string OrderNumber,
    string TableLabel,
    string KitchenLanguageCode,
    bool IsRush,
    IReadOnlyList<PrintLineItem> Lines);

public interface IReceiptPrinter
{
    Task<PrinterHealthStatus> GetStatusAsync(CancellationToken ct = default);
    Task PrintReceiptAsync(ReceiptPrintDocument doc, CancellationToken ct = default);
}

public interface IKotPrinter
{
    Task<PrinterHealthStatus> GetStatusAsync(CancellationToken ct = default);
    Task PrintKotAsync(KotPrintDocument doc, CancellationToken ct = default);
}

public interface ICashDrawer
{
    Task KickOpenAsync(string reason, string? overrideApprovalToken = null, CancellationToken ct = default);
}

public sealed class BarcodeScannedEventArgs : EventArgs
{
    public string Symbology { get; }
    public string Code { get; }
    public BarcodeScannedEventArgs(string symbology, string code) { Symbology = symbology; Code = code; }
}

public interface IBarcodeScanner
{
    event EventHandler<BarcodeScannedEventArgs>? Scanned;
}

public interface IWeighingScale
{
    Task<decimal> ReadWeightGramsAsync(CancellationToken ct = default);
}

public sealed class BumpBarKeyEventArgs : EventArgs
{
    public string KeyCode { get; }
    public BumpBarKeyEventArgs(string keyCode) => KeyCode = keyCode;
}

public interface IBumpBar
{
    event EventHandler<BumpBarKeyEventArgs>? KeyPressed;
}

public sealed record TerminalSaleRequest(Guid TransactionId, string ProviderId, long AmountMinor, string CurrencyCode);

/// <summary>
/// PCI-DSS v4.0 compliant P2PE payment terminal response (masked last-4 + gateway reference only).
/// </summary>
public sealed record TerminalSaleResult(
    bool Approved,
    string GatewayReference,
    string? MaskedLast4,
    string StatusCode,
    string? DynamicQrPayload = null);

public interface IPaymentTerminalDriver
{
    string ProviderId { get; }
    Task<TerminalSaleResult> ProcessSaleAsync(TerminalSaleRequest request, CancellationToken ct = default);
}
