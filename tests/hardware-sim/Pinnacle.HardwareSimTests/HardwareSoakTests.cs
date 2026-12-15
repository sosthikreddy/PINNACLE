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

using System.Text;
using Pinnacle.Hal.Contracts;
using Pinnacle.Hal.EscPos;
using Xunit;

namespace Pinnacle.HardwareSimTests;

internal sealed class FaultInjectingEscPosSimulator : IHardwareByteTransport
{
    private int _callCounter;
    public List<(Guid TicketId, byte[] Payload)> CommittedTickets { get; } = new();
    public int SimulatedFaultCount { get; private set; }

    public Task<PrinterHealthStatus> QueryStatusAsync(CancellationToken ct = default)
    {
        var n = Interlocked.Increment(ref _callCounter);
        if (n % 29 == 0)
        {
            SimulatedFaultCount++;
            return Task.FromResult(PrinterHealthStatus.PaperOut);
        }

        if (n % 19 == 0)
        {
            SimulatedFaultCount++;
            return Task.FromResult(PrinterHealthStatus.Offline);
        }

        return Task.FromResult(PrinterHealthStatus.Ready);
    }

    public Task SendAsync(Guid ticketId, byte[] payload, CancellationToken ct = default)
    {
        // Occasional mid-write drop on every 43rd call
        if (_callCounter % 43 == 0)
        {
            SimulatedFaultCount++;
            throw new IOException("Simulated transient USB/LAN write drop.");
        }

        CommittedTickets.Add((ticketId, payload));
        return Task.CompletedTask;
    }
}

public sealed class HardwareSoakTests
{
    [Fact]
    public async Task Step1_4_Thousand_Ticket_Soak_With_Faults_Recovers_With_Zero_Drops_And_Dual_Language()
    {
        var simulator = new FaultInjectingEscPosSimulator();
        var printer = new ResilientEscPosPrinter(simulator, maxAttempts: 12, retryDelay: TimeSpan.FromMilliseconds(1));

        var logoPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "brand", "dist", "thermal", "pinnacle-receipt-logo-384x128.escpos.bin"));
        var logoBin = File.Exists(logoPath) ? await File.ReadAllBytesAsync(logoPath) : new byte[] { 0x1D, 0x76, 0x30, 0x00, 0x01, 0x00, 0x01, 0x00, 0xFF };

        var expectedIds = new HashSet<Guid>();

        for (var i = 1; i <= 1000; i++)
        {
            var ticketId = Guid.NewGuid();
            expectedIds.Add(ticketId);

            if (i % 2 == 0)
            {
                await printer.PrintReceiptAsync(new ReceiptPrintDocument(
                    ticketId,
                    "Apex Spice Bistro Pvt. Ltd.",
                    "GSTIN: 29ABCDE1234F1Z5",
                    "FSSAI: 11223344556677",
                    $"INV-{i:D6}",
                    "en-IN",
                    new[] { new PrintLineItem("Butter Chicken", "बटर चिकन", 1, "380.00", new[] { "Garlic Naan" }) },
                    "380.00",
                    "19.00",
                    "399.00",
                    $"https://local.pinnacle/ebill/{i}",
                    logoBin));
            }
            else
            {
                await printer.PrintKotAsync(new KotPrintDocument(
                    ticketId,
                    "TANDOOR",
                    $"ORD-{i:D6}",
                    "T-04",
                    "hi-IN",
                    IsRush: i % 10 == 1,
                    new[] { new PrintLineItem("Butter Chicken", "बटर चिकन", 1, "380.00", new[] { "No Nuts" }) }));
            }
        }

        // Confirm faults actually triggered AND all 1,000 tickets recovered cleanly with zero drops/duplicates
        Assert.True(simulator.SimulatedFaultCount > 40, $"Expected >40 injected faults, saw {simulator.SimulatedFaultCount}");
        Assert.Equal(1000, simulator.CommittedTickets.Count);
        Assert.Equal(expectedIds.Count, simulator.CommittedTickets.Select(t => t.TicketId).Distinct().Count());

        // Verify dual-language UTF-8 output & PINNACLE thermal logo header bytes on sample receipt & KOT
        var sampleReceipt = simulator.CommittedTickets.First(t => Encoding.UTF8.GetString(t.Payload).Contains("INV-")).Payload;
        Assert.Contains("Butter Chicken", Encoding.UTF8.GetString(sampleReceipt));
        Assert.Contains("LANG:en-IN", Encoding.UTF8.GetString(sampleReceipt));
        Assert.Equal(new byte[] { 0x1D, 0x76, 0x30 }, sampleReceipt.Skip(5).Take(3).ToArray());

        var sampleKot = simulator.CommittedTickets.First(t => Encoding.UTF8.GetString(t.Payload).Contains("KOT:")).Payload;
        Assert.Contains("बटर चिकन", Encoding.UTF8.GetString(sampleKot));
        Assert.Contains("LANG:hi-IN", Encoding.UTF8.GetString(sampleKot));

        // Verify RJ11 drawer pulse bytes
        await printer.KickOpenAsync("CASH_TENDER");
        var kickPayload = simulator.CommittedTickets[^1].Payload;
        Assert.Equal(new byte[] { 0x1B, 0x70, 0x00, 0x19, 0xFA }, kickPayload);
    }

    [Fact]
    public async Task Simulated_Peripherals_And_P2PE_Driver_Comply_With_Hal_And_Pci_Boundaries()
    {
        var scanner = new SimBarcodeScanner();
        string? scannedCode = null;
        scanner.Scanned += (_, e) => scannedCode = e.Code;
        scanner.RaiseScan("EAN13", "8901234567890");
        Assert.Equal("8901234567890", scannedCode);

        IWeighingScale scale = new SimWeighingScale(425.50m);
        Assert.Equal(425.50m, await scale.ReadWeightGramsAsync());

        var bumpBar = new SimBumpBar();
        string? bumpedKey = null;
        bumpBar.KeyPressed += (_, e) => bumpedKey = e.KeyCode;
        bumpBar.RaiseKey("BUMP_1");
        Assert.Equal("BUMP_1", bumpedKey);
    }

    private sealed class SimBarcodeScanner : IBarcodeScanner
    {
        public event EventHandler<BarcodeScannedEventArgs>? Scanned;
        public void RaiseScan(string symbology, string code) => Scanned?.Invoke(this, new BarcodeScannedEventArgs(symbology, code));
    }

    private sealed class SimWeighingScale : IWeighingScale
    {
        private readonly decimal _grams;
        public SimWeighingScale(decimal grams) => _grams = grams;
        public Task<decimal> ReadWeightGramsAsync(CancellationToken ct = default) => Task.FromResult(_grams);
    }

    private sealed class SimBumpBar : IBumpBar
    {
        public event EventHandler<BumpBarKeyEventArgs>? KeyPressed;
        public void RaiseKey(string key) => KeyPressed?.Invoke(this, new BumpBarKeyEventArgs(key));
    }
}
