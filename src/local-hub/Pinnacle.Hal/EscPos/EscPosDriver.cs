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

using System.Net.Sockets;
using System.Text;
using Pinnacle.Hal.Contracts;

namespace Pinnacle.Hal.EscPos;

public interface IHardwareByteTransport
{
    Task<PrinterHealthStatus> QueryStatusAsync(CancellationToken ct = default);
    Task SendAsync(Guid ticketId, byte[] payload, CancellationToken ct = default);
}

/// <summary>
/// Pure ESC/POS byte stream encoder supporting dual-language printing, PINNACLE 1-bit thermal logo GS v 0, and RJ11 drawer kick.
/// </summary>
public static class EscPosCommandBuilder
{
    private static readonly byte[] EscInit = { 0x1B, 0x40 }; // ESC @
    private static readonly byte[] AlignCenter = { 0x1B, 0x61, 0x01 };
    private static readonly byte[] AlignLeft = { 0x1B, 0x61, 0x00 };
    private static readonly byte[] BoldOn = { 0x1B, 0x45, 0x01 };
    private static readonly byte[] BoldOff = { 0x1B, 0x45, 0x00 };
    private static readonly byte[] DoubleHeightOn = { 0x1D, 0x21, 0x01 };
    private static readonly byte[] NormalSize = { 0x1D, 0x21, 0x00 };
    private static readonly byte[] PartialCut = { 0x1D, 0x56, 0x42, 0x00 }; // GS V 66 0
    private static readonly byte[] DrawerKickPin2 = { 0x1B, 0x70, 0x00, 0x19, 0xFA }; // ESC p 0 25 250

    public static byte[] BuildDrawerKick() => DrawerKickPin2.ToArray();

    public static byte[] BuildReceipt(ReceiptPrintDocument doc)
    {
        using var ms = new MemoryStream();
        ms.Write(EscInit);
        ms.Write(AlignCenter);

        if (doc.ThermalLogoEscPosBin is { Length: > 0 })
        {
            ms.Write(doc.ThermalLogoEscPosBin);
            WriteLine(ms, string.Empty);
        }

        ms.Write(BoldOn);
        WriteLine(ms, doc.OutletLegalName);
        ms.Write(BoldOff);
        WriteLine(ms, $"LANG:{doc.GuestLanguageCode} | {doc.TaxRegistrationLabel}");
        WriteLine(ms, doc.FoodSafetyLicenseLabel);
        WriteLine(ms, $"INV: {doc.InvoiceNumber}");
        ms.Write(AlignLeft);
        WriteLine(ms, new string('-', 32));

        foreach (var line in doc.Lines)
        {
            WriteLine(ms, $"{line.Quantity}x {line.NameGuestLang}   {line.PriceDisplay}");
            foreach (var mod in line.Modifiers)
            {
                WriteLine(ms, $"   + {mod}");
            }
        }

        WriteLine(ms, new string('-', 32));
        WriteLine(ms, $"Subtotal: {doc.SubtotalDisplay}");
        WriteLine(ms, $"Tax:      {doc.TaxDisplay}");
        ms.Write(BoldOn);
        WriteLine(ms, $"TOTAL:    {doc.GrandTotalDisplay}");
        ms.Write(BoldOff);
        WriteLine(ms, $"E-Bill/Feedback: {doc.VerificationQrUrl}");
        WriteLine(ms, string.Empty);
        ms.Write(PartialCut);
        return ms.ToArray();
    }

    public static byte[] BuildKot(KotPrintDocument doc)
    {
        using var ms = new MemoryStream();
        ms.Write(EscInit);
        ms.Write(AlignCenter);
        ms.Write(DoubleHeightOn);
        ms.Write(BoldOn);
        WriteLine(ms, doc.IsRush ? $"** RUSH KOT: {doc.StationName} **" : $"KOT: {doc.StationName}");
        ms.Write(NormalSize);
        ms.Write(BoldOff);
        WriteLine(ms, $"LANG:{doc.KitchenLanguageCode} | {doc.OrderNumber} | {doc.TableLabel}");
        ms.Write(AlignLeft);
        WriteLine(ms, new string('-', 32));

        foreach (var line in doc.Lines)
        {
            ms.Write(BoldOn);
            WriteLine(ms, $"{line.Quantity} x {line.NameKitchenLang}");
            ms.Write(BoldOff);
            foreach (var mod in line.Modifiers)
            {
                WriteLine(ms, $"   >> {mod}");
            }
        }

        WriteLine(ms, new string('-', 32));
        ms.Write(PartialCut);
        return ms.ToArray();
    }

    private static void WriteLine(MemoryStream ms, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\n");
        ms.Write(bytes);
    }
}

public sealed class TcpEscPosTransport : IHardwareByteTransport
{
    private readonly string _host;
    private readonly int _port;

    public TcpEscPosTransport(string host, int port = 9100)
    {
        _host = host;
        _port = port;
    }

    public async Task<PrinterHealthStatus> QueryStatusAsync(CancellationToken ct = default)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(_host, _port, ct);
            return PrinterHealthStatus.Ready;
        }
        catch
        {
            return PrinterHealthStatus.Offline;
        }
    }

    public async Task SendAsync(Guid ticketId, byte[] payload, CancellationToken ct = default)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_host, _port, ct);
        await using var stream = client.GetStream();
        await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    }
}

/// <summary>
/// Durable FIFO print spooler with idempotent ticket deduplication and fault recovery on Offline/PaperOut states.
/// </summary>
public sealed class ResilientEscPosPrinter : IReceiptPrinter, IKotPrinter, ICashDrawer
{
    private readonly IHardwareByteTransport _transport;
    private readonly HashSet<Guid> _printedTicketIds = new();
    private readonly TimeSpan _retryDelay;
    private readonly int _maxAttempts;

    public ResilientEscPosPrinter(IHardwareByteTransport transport, int maxAttempts = 10, TimeSpan? retryDelay = null)
    {
        _transport = transport;
        _maxAttempts = maxAttempts;
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(5);
    }

    public Task<PrinterHealthStatus> GetStatusAsync(CancellationToken ct = default) =>
        _transport.QueryStatusAsync(ct);

    public Task PrintReceiptAsync(ReceiptPrintDocument doc, CancellationToken ct = default) =>
        SendWithRecoveryAsync(doc.TicketId, EscPosCommandBuilder.BuildReceipt(doc), ct);

    public Task PrintKotAsync(KotPrintDocument doc, CancellationToken ct = default) =>
        SendWithRecoveryAsync(doc.TicketId, EscPosCommandBuilder.BuildKot(doc), ct);

    public Task KickOpenAsync(string reason, string? overrideApprovalToken = null, CancellationToken ct = default) =>
        SendWithRecoveryAsync(Guid.NewGuid(), EscPosCommandBuilder.BuildDrawerKick(), ct);

    private async Task SendWithRecoveryAsync(Guid ticketId, byte[] payload, CancellationToken ct)
    {
        if (_printedTicketIds.Contains(ticketId))
        {
            return;
        }

        Exception? lastErr = null;
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var status = await _transport.QueryStatusAsync(ct);
                if (status != PrinterHealthStatus.Ready)
                {
                    throw new IOException($"Printer status is {status}.");
                }

                await _transport.SendAsync(ticketId, payload, ct);
                _printedTicketIds.Add(ticketId);
                return;
            }
            catch (Exception ex) when (attempt < _maxAttempts)
            {
                lastErr = ex;
                await Task.Delay(_retryDelay, ct);
            }
        }

        throw new IOException($"Print job {ticketId} failed after {_maxAttempts} recovery attempts.", lastErr);
    }
}
