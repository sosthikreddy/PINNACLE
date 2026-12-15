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
using Npgsql;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Media;
using SkiaSharp;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class MenuMediaAndOrderTests
{
    private static byte[] CreateJpegWithInjectedExifAndGps(int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.DarkSlateBlue);
            using var p = new SKPaint { Color = SKColors.Goldenrod, IsAntialias = true };
            canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) * 0.35f, p);
        }

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
        var cleanJpeg = data.ToArray();

        // Inject synthetic APP1 EXIF/GPS segment right after JPEG SOI (FF D8)
        var exifPayload = Encoding.ASCII.GetBytes("Exif\0\0MM\0*GPSLatitude=12.9716N,GPSLongitude=77.5946E");
        var segLen = (ushort)(exifPayload.Length + 2);
        using var ms = new MemoryStream();
        ms.Write(cleanJpeg, 0, 2); // FF D8
        ms.WriteByte(0xFF);
        ms.WriteByte(0xE1); // APP1
        ms.WriteByte((byte)(segLen >> 8));
        ms.WriteByte((byte)(segLen & 0xFF));
        ms.Write(exifPayload, 0, exifPayload.Length);
        ms.Write(cleanJpeg, 2, cleanJpeg.Length - 2);
        return ms.ToArray();
    }

    [Fact]
    public void FoodPhotoPipeline_Produces_4_Clean_Renditions_Strips_Exif_And_Rejects_Svg_Polyglots()
    {
        var tempMediaRoot = Path.Combine(Path.GetTempPath(), $"pinnacle-media-{Guid.NewGuid():N}");
        try
        {
            // 1. Negative tests: SVG, HTML, and JPEG+<script> polyglot rejected (400 / MediaValidationException)
            var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
            Assert.Throws<MediaValidationException>(() => FoodPhotoPipeline.ProcessAndSanitize(svgBytes));

            var htmlBytes = Encoding.UTF8.GetBytes("<!doctype html><html><body>xss</body></html>");
            Assert.Throws<MediaValidationException>(() => FoodPhotoPipeline.ProcessAndSanitize(htmlBytes));

            var validJpegWithExif = CreateJpegWithInjectedExifAndGps(1600, 1200);
            var polyglot = validJpegWithExif.Concat(Encoding.ASCII.GetBytes("<script>evil()</script>")).ToArray();
            var polyEx = Assert.Throws<MediaValidationException>(() => FoodPhotoPipeline.ProcessAndSanitize(polyglot));
            Assert.Equal("POLYGLOT_PAYLOAD_REJECTED", polyEx.ErrorCode);

            // 2. Positive test: valid JPEG with EXIF/GPS produces 4 deterministic profiles with ZERO EXIF/GPS & ETag 304
            var storage = new MediaStorageService(tempMediaRoot);
            var saved = storage.SavePhoto(validJpegWithExif, focalX: 0.5f, focalY: 0.5f);
            Assert.Equal(4, saved.Renditions.Count);

            var expectedTargets = new (FoodPhotoProfile Profile, int W, int H, int MaxBytes, string Mime)[]
            {
                (FoodPhotoProfile.Thumb128, 128, 128, 18 * 1024, "image/webp"),
                (FoodPhotoProfile.Card400, 400, 300, 55 * 1024, "image/webp"),
                (FoodPhotoProfile.Hero1080, 1080, 720, 180 * 1024, "image/webp"),
                (FoodPhotoProfile.AggregatorSquare1200, 1200, 1200, 1500 * 1024, "image/jpeg")
            };

            foreach (var (prof, w, h, maxBytes, mime) in expectedTargets)
            {
                var r = saved.Renditions[prof];
                Assert.Equal(w, r.Width);
                Assert.Equal(h, r.Height);
                Assert.Equal(mime, r.ContentType);
                Assert.True(r.Bytes.Length <= maxBytes, $"{prof} exceeded {maxBytes} bytes: got {r.Bytes.Length}");

                // Assert zero EXIF/GPS/XMP markers anywhere in output bytes
                var rawAscii = Encoding.ASCII.GetString(r.Bytes);
                Assert.DoesNotContain("Exif", rawAscii, StringComparison.Ordinal);
                Assert.DoesNotContain("GPSLatitude", rawAscii, StringComparison.Ordinal);
                Assert.DoesNotContain("http://ns.adobe.com/xap", rawAscii, StringComparison.Ordinal);

                // Verify ETag cache hit (304 NotModified)
                var fetch1 = storage.GetRendition(saved.MediaId, prof)!;
                Assert.False(fetch1.NotModified);
                var fetch304 = storage.GetRendition(saved.MediaId, prof, fetch1.ETagSha256)!;
                Assert.True(fetch304.NotModified);
                Assert.Empty(fetch304.Content);
            }
        }
        finally
        {
            if (Directory.Exists(tempMediaRoot))
            {
                Directory.Delete(tempMediaRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Step1_3_Menu_Order_Kot_Idempotency_86_Broadcast_And_Zero_Variance_Blind_Close_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_pos_{Guid.NewGuid():N}"[..28];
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
            var ledger = new InvoiceLedgerService(dbCsb.ConnectionString);
            var pos = new PosOrderLifecycleService(dbCsb.ConnectionString, ledger);
            await pos.ApplyCoreAndPosMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var cashierId = Guid.NewGuid();
            var categoryId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var modGroupId = Guid.NewGuid();
            var modSpiceMild = Guid.NewGuid();
            var modSpiceHot = Guid.NewGuid();
            var tableId = Guid.NewGuid();

            var gst5 = new TaxRuleGroup("GST-5", false, new[]
            {
                new TaxComponentRule("CGST", "CGST 2.5%", 250),
                new TaxComponentRule("SGST", "SGST 2.5%", 250)
            });

            await pos.UpsertMenuItemAsync(
                outletId, categoryId, "Mains", itemId, "PTK", "SKU-PTK",
                "Paneer Tikka", "पनीर टिक्का", "VEG", "996331", "GST-5", "TANDOOR",
                basePriceMinor: 20_000, isTaxInclusive: false, primaryMediaId: null);

            await pos.AddModifierGroupAsync(modGroupId, itemId, "Spice Level (Required 1)", 1, 1, new[]
            {
                (modSpiceMild, "Mild", 0L),
                (modSpiceHot, "Extra Peri-Peri", 2_000L)
            });

            await pos.CreateTableAsync(outletId, tableId, "T-04", "Main Hall", 4);
            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 100_000);

            // Missing required modifier fails
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pos.CreateOrderWithLinesAsync(
                    UuidV7.NewGuid(), outletId, tableId, "DINE_IN",
                    new[] { new OrderLineAddInput(itemId, 1, Array.Empty<Guid>()) },
                    gst5));

            // Valid order creation + idempotency replay
            var orderIdemp = UuidV7.NewGuid();
            var order1 = await pos.CreateOrderWithLinesAsync(
                orderIdemp, outletId, tableId, "DINE_IN",
                new[] { new OrderLineAddInput(itemId, 2, new[] { modSpiceHot }) }, // 2 * (20,000 + 2,000) = 44,000 + 5% (2,200) = 46,200
                gst5);
            Assert.False(order1.ReplayedFromIdempotency);
            Assert.Equal(44_000, order1.SubtotalMinor);
            Assert.Equal(2_200, order1.TaxTotalMinor);
            Assert.Equal(46_200, order1.GrandTotalMinor);

            var orderReplay = await pos.CreateOrderWithLinesAsync(
                orderIdemp, outletId, tableId, "DINE_IN",
                new[] { new OrderLineAddInput(itemId, 2, new[] { modSpiceHot }) },
                gst5);
            Assert.True(orderReplay.ReplayedFromIdempotency);
            Assert.Equal(order1.OrderId, orderReplay.OrderId);

            // Fire KOT + replay with same idempotency key -> ZERO duplicate KOTs!
            var kotIdemp = UuidV7.NewGuid();
            var kot1 = await pos.FireOrderKotIdempotentAsync(kotIdemp, outletId, order1.OrderId);
            Assert.False(kot1.ReplayedFromIdempotency);
            Assert.Single(kot1.KotIds);

            var kotReplay = await pos.FireOrderKotIdempotentAsync(kotIdemp, outletId, order1.OrderId);
            Assert.True(kotReplay.ReplayedFromIdempotency);
            Assert.Equal(kot1.KotIds, kotReplay.KotIds);

            await using (var checkKotConn = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await checkKotConn.OpenAsync();
                await using var cnt = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.kitchen_tickets WHERE order_id = @oid;", checkKotConn);
                cnt.Parameters.AddWithValue("oid", order1.OrderId);
                Assert.Equal(1, (int)(await cnt.ExecuteScalarAsync())!);
            }

            // Menu price change after order does NOT mutate frozen order_line snapshot
            await pos.UpsertMenuItemAsync(
                outletId, categoryId, "Mains", itemId, "PTK", "SKU-PTK",
                "Paneer Tikka", "पनीर टिक्का", "VEG", "996331", "GST-5", "TANDOOR",
                basePriceMinor: 99_000, isTaxInclusive: false, primaryMediaId: null);

            // Settle split tenders: 26,200 CASH + 20,000 DYNAMIC_UPI_QR = 46,200
            var settleIdemp = UuidV7.NewGuid();
            var inv = await pos.CloseOrderAndRecordPaymentsAsync(
                settleIdemp, tenantId, outletId, order1.OrderId, shiftId, cashierId, terminalId,
                "INV-POS", "IN-GST-DPDP", "INR", gst5,
                new[]
                {
                    ("CASH", 26_200L, "CASH-DRAWER", (string?)null),
                    ("DYNAMIC_UPI_QR", 20_000L, "UPI-TXN-88123", (string?)null)
                });
            Assert.Equal(46_200, inv.GrandTotalMinor);

            // Zero-variance blind shift close: float 100,000 + cash sales 26,200 = 126,200
            var closeReport = await pos.BlindCloseShiftAsync(shiftId, countedCashMinor: 126_200);
            Assert.Equal(126_200, closeReport.ExpectedCashMinor);
            Assert.Equal(0L, closeReport.VarianceMinor);

            // Real-time 86 broadcast fires event and blocks subsequent order
            CatalogAvailabilityChange? captured86 = null;
            pos.AvailabilityChanged += ev => captured86 = ev;
            await pos.ToggleItemAvailabilityAsync(outletId, itemId, isAvailable: false);
            Assert.NotNull(captured86);
            Assert.False(captured86!.IsAvailable);

            var blocked86Ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pos.CreateOrderWithLinesAsync(
                    UuidV7.NewGuid(), outletId, tableId, "DINE_IN",
                    new[] { new OrderLineAddInput(itemId, 1, new[] { modSpiceMild }) },
                    gst5));
            Assert.StartsWith("ITEM_86_UNAVAILABLE", blocked86Ex.Message);
        }
        finally
        {
            await using var cleanupConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await cleanupConn.OpenAsync();
            await using var termCmd = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                cleanupConn);
            termCmd.Parameters.AddWithValue("db", testDb);
            await termCmd.ExecuteNonQueryAsync();
            await using var dropDb = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDb}\";", cleanupConn);
            await dropDb.ExecuteNonQueryAsync();
        }
    }
}
