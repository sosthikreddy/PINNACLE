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
using SkiaSharp;

namespace Pinnacle.BrandGenerator;

internal static class Program
{
    private static readonly SKColor ObsidianSlate = SKColor.Parse("#0F172A");
    private static readonly SKColor MidnightNavy = SKColor.Parse("#1E293B");
    private static readonly SKColor DeepAbyss = SKColor.Parse("#090E1A");
    private static readonly SKColor WarmGold = SKColor.Parse("#D4AF37");
    private static readonly SKColor ChampagneGold = SKColor.Parse("#F3D37A");
    private static readonly SKColor BronzeGold = SKColor.Parse("#B58D22");
    private static readonly SKColor CrispIvory = SKColor.Parse("#F8FAFC");
    private static readonly SKColor MutedSlate = SKColor.Parse("#94A3B8");

    public static int Main(string[] args)
    {
        var repoRoot = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

        var distRoot = Path.Combine(repoRoot, "brand", "dist");
        var winDir = Path.Combine(distRoot, "windows");
        var androidDir = Path.Combine(distRoot, "android");
        var webDir = Path.Combine(distRoot, "web");
        var thermalDir = Path.Combine(distRoot, "thermal");

        Directory.CreateDirectory(winDir);
        Directory.CreateDirectory(androidDir);
        Directory.CreateDirectory(webDir);
        Directory.CreateDirectory(thermalDir);

        // 1. Windows WinUI 3 / MSIX square, wide, splash, and multi-frame .ICO
        GenerateSquareIcon(Path.Combine(winDir, "Square44x44Logo.png"), 44, true);
        GenerateSquareIcon(Path.Combine(winDir, "Square44x44Logo.scale-200.png"), 88, true);
        GenerateSquareIcon(Path.Combine(winDir, "Square150x150Logo.png"), 150, true);
        GenerateSquareIcon(Path.Combine(winDir, "Square150x150Logo.scale-200.png"), 300, true);
        GenerateSquareIcon(Path.Combine(winDir, "StoreLogo.png"), 50, true);
        GenerateSquareIcon(Path.Combine(winDir, "StoreLogo.scale-200.png"), 100, true);
        GenerateWideBanner(Path.Combine(winDir, "Wide310x150Logo.png"), 310, 150, includeSubtitle: true);
        GenerateWideBanner(Path.Combine(winDir, "Wide310x150Logo.scale-200.png"), 620, 300, includeSubtitle: true);
        GenerateWideBanner(Path.Combine(winDir, "SplashScreen.png"), 620, 300, includeSubtitle: true);
        GenerateWideBanner(Path.Combine(winDir, "SplashScreen.scale-200.png"), 1240, 600, includeSubtitle: true);
        GenerateMultiSizeIco(Path.Combine(winDir, "AppIcon.ico"), new[] { 16, 24, 32, 48, 64, 128, 256 });

        // 2. Android mipmaps + adaptive foreground + Play Store 512px
        var androidDensities = new (string Folder, int LauncherPx, int ForegroundPx)[]
        {
            ("mipmap-mdpi", 48, 108),
            ("mipmap-hdpi", 72, 162),
            ("mipmap-xhdpi", 96, 216),
            ("mipmap-xxhdpi", 144, 324),
            ("mipmap-xxxhdpi", 192, 432)
        };

        foreach (var (folder, launcherPx, fgPx) in androidDensities)
        {
            var dir = Path.Combine(androidDir, folder);
            Directory.CreateDirectory(dir);
            GenerateSquareIcon(Path.Combine(dir, "ic_launcher.png"), launcherPx, roundedSquircle: true);
            GenerateCircleIcon(Path.Combine(dir, "ic_launcher_round.png"), launcherPx);
            GenerateForegroundIcon(Path.Combine(dir, "ic_launcher_foreground.png"), fgPx);
        }

        GenerateSquareIcon(Path.Combine(androidDir, "play-store-icon-512.png"), 512, roundedSquircle: false);

        // 3. Web Admin Portal & Guest QR Favicons
        GenerateSquareIcon(Path.Combine(webDir, "favicon-16x16.png"), 16, roundedSquircle: true);
        GenerateSquareIcon(Path.Combine(webDir, "favicon-32x32.png"), 32, roundedSquircle: true);
        GenerateSquareIcon(Path.Combine(webDir, "apple-touch-icon-180x180.png"), 180, roundedSquircle: false);
        GenerateSquareIcon(Path.Combine(webDir, "icon-192.png"), 192, roundedSquircle: true);
        GenerateSquareIcon(Path.Combine(webDir, "icon-512.png"), 512, roundedSquircle: true);

        // 4. ESC/POS 1-Bit Monochrome Thermal Receipt Header Logo (384px width for 58mm/80mm)
        GenerateThermalMonochromeAsset(
            Path.Combine(thermalDir, "pinnacle-receipt-logo-384x128.png"),
            Path.Combine(thermalDir, "pinnacle-receipt-logo-384x128.escpos.bin"));

        // 5. Brand Showcase Sheet (1200x630)
        GenerateBrandSheet(Path.Combine(distRoot, "pinnacle-brand-sheet.png"));

        Console.WriteLine($"Generated PINNACLE custom logo assets in: {distRoot}");
        return 0;
    }

    private static void DrawCrestGeometry(SKCanvas canvas, float size, bool monochromeBlack)
    {
        var scale = size / 1024f;
        canvas.Save();
        canvas.Scale(scale, scale);

        using var litPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var shadowPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };

        if (monochromeBlack)
        {
            litPaint.IsAntialias = false;
            shadowPaint.IsAntialias = false;
            litPaint.Color = SKColors.Black;
            shadowPaint.Color = SKColors.Black;
        }
        else
        {
            litPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(250, 200),
                new SKPoint(760, 760),
                new[] { ChampagneGold, WarmGold },
                SKShaderTileMode.Clamp);
            shadowPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(512, 316),
                new SKPoint(740, 740),
                new[] { WarmGold, BronzeGold },
                SKShaderTileMode.Clamp);
        }

        // Zenith Diamond
        using (var diamond = new SKPath())
        {
            diamond.MoveTo(512, 214);
            diamond.LineTo(554, 256);
            diamond.LineTo(512, 298);
            diamond.LineTo(470, 256);
            diamond.Close();
            canvas.DrawPath(diamond, litPaint);
        }

        // Left Architectural Wing
        using (var leftWing = new SKPath())
        {
            leftWing.MoveTo(512, 316);
            leftWing.LineTo(288, 728);
            leftWing.LineTo(388, 728);
            leftWing.LineTo(512, 504);
            leftWing.Close();
            canvas.DrawPath(leftWing, litPaint);
        }

        // Right Architectural Wing
        using (var rightWing = new SKPath())
        {
            rightWing.MoveTo(512, 316);
            rightWing.LineTo(736, 728);
            rightWing.LineTo(636, 728);
            rightWing.LineTo(512, 504);
            rightWing.Close();
            canvas.DrawPath(rightWing, shadowPaint);
        }

        // Inner Keystone Spire
        using (var keystone = new SKPath())
        {
            keystone.MoveTo(512, 544);
            keystone.LineTo(580, 676);
            keystone.LineTo(444, 676);
            keystone.Close();
            canvas.DrawPath(keystone, litPaint);
        }

        // Foundation Plinth
        canvas.DrawRoundRect(new SKRoundRect(new SKRect(412, 698, 612, 734), 8, 8), shadowPaint);

        canvas.Restore();
    }

    private static void DrawSquircleBackground(SKCanvas canvas, float size, bool roundedSquircle)
    {
        var scale = size / 1024f;
        canvas.Save();
        canvas.Scale(scale, scale);

        using var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(1024, 1024),
                new[] { MidnightNavy, ObsidianSlate, DeepAbyss },
                new[] { 0f, 0.55f, 1f },
                SKShaderTileMode.Clamp)
        };

        var outerRect = roundedSquircle ? new SKRect(32, 32, 992, 992) : new SKRect(0, 0, 1024, 1024);
        var radius = roundedSquircle ? 216f : 0f;
        canvas.DrawRoundRect(new SKRoundRect(outerRect, radius, radius), bgPaint);

        using var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(4f, 4f / Math.Max(scale, 0.05f) * scale),
            Color = WarmGold.WithAlpha(88)
        };

        var innerRect = roundedSquircle ? new SKRect(52, 52, 972, 972) : new SKRect(28, 28, 996, 996);
        var innerRadius = roundedSquircle ? 196f : 24f;
        canvas.DrawRoundRect(new SKRoundRect(innerRect, innerRadius, innerRadius), borderPaint);

        canvas.Restore();
    }

    private static void GenerateSquareIcon(string outputPath, int sizePx, bool roundedSquircle)
    {
        using var surface = SKSurface.Create(new SKImageInfo(sizePx, sizePx, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        DrawSquircleBackground(canvas, sizePx, roundedSquircle);
        DrawCrestGeometry(canvas, sizePx, monochromeBlack: false);
        SavePng(surface, outputPath);
    }

    private static void GenerateCircleIcon(string outputPath, int sizePx)
    {
        using var surface = SKSurface.Create(new SKImageInfo(sizePx, sizePx, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        using (var clipPath = new SKPath())
        {
            clipPath.AddOval(new SKRect(0, 0, sizePx, sizePx));
            canvas.ClipPath(clipPath, antialias: true);
        }

        DrawSquircleBackground(canvas, sizePx, roundedSquircle: false);
        DrawCrestGeometry(canvas, sizePx, monochromeBlack: false);
        SavePng(surface, outputPath);
    }

    private static void GenerateForegroundIcon(string outputPath, int sizePx)
    {
        using var surface = SKSurface.Create(new SKImageInfo(sizePx, sizePx, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        DrawCrestGeometry(canvas, sizePx, monochromeBlack: false);
        SavePng(surface, outputPath);
    }

    private static void GenerateWideBanner(string outputPath, int widthPx, int heightPx, bool includeSubtitle)
    {
        using var surface = SKSurface.Create(new SKImageInfo(widthPx, heightPx, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;

        using var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(widthPx, heightPx),
                new[] { MidnightNavy, ObsidianSlate, DeepAbyss },
                new[] { 0f, 0.6f, 1f },
                SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(0, 0, widthPx, heightPx, bgPaint);

        var emblemSize = heightPx * 0.68f;
        var emblemX = widthPx * 0.08f;
        var emblemY = (heightPx - emblemSize) / 2f;

        canvas.Save();
        canvas.Translate(emblemX, emblemY);
        DrawSquircleBackground(canvas, emblemSize, roundedSquircle: true);
        DrawCrestGeometry(canvas, emblemSize, monochromeBlack: false);
        canvas.Restore();

        var textX = emblemX + emblemSize + (widthPx * 0.055f);
        using var typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var titlePaint = new SKPaint
        {
            IsAntialias = true,
            Color = CrispIvory,
            Typeface = typeface,
            TextSize = heightPx * 0.25f
        };
        var titleY = includeSubtitle ? heightPx * 0.50f : heightPx * 0.58f;
        DrawSpacedText(canvas, "PINNACLE", textX, titleY, titlePaint, heightPx * 0.045f);

        if (includeSubtitle)
        {
            using var subPaint = new SKPaint
            {
                IsAntialias = true,
                Color = WarmGold,
                Typeface = typeface,
                TextSize = heightPx * 0.085f
            };
            DrawSpacedText(canvas, "LOCAL-FIRST HOSPITALITY OS", textX, heightPx * 0.66f, subPaint, heightPx * 0.014f);
        }

        SavePng(surface, outputPath);
    }

    private static void GenerateBrandSheet(string outputPath)
    {
        const int width = 1200;
        const int height = 630;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;

        using var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(width, height),
                new[] { MidnightNavy, ObsidianSlate, DeepAbyss },
                new[] { 0f, 0.5f, 1f },
                SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2, Color = WarmGold.WithAlpha(90) };
        canvas.DrawRect(24, 24, width - 48, height - 48, border);

        // Large Primary Squircle Logo
        canvas.Save();
        canvas.Translate(84, 115);
        DrawSquircleBackground(canvas, 320, roundedSquircle: true);
        DrawCrestGeometry(canvas, 320, monochromeBlack: false);
        canvas.Restore();

        // Wordmark + Palette Swatches
        using var boldFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var titlePaint = new SKPaint { IsAntialias = true, Color = CrispIvory, Typeface = boldFace, TextSize = 68 };
        DrawSpacedText(canvas, "PINNACLE", 460, 220, titlePaint, 10);

        using var subPaint = new SKPaint { IsAntialias = true, Color = WarmGold, Typeface = boldFace, TextSize = 22 };
        DrawSpacedText(canvas, "ARCHITECTURAL APEX BRAND SYSTEM", 462, 265, subPaint, 3.5f);

        using var descPaint = new SKPaint { IsAntialias = true, Color = MutedSlate, Typeface = boldFace, TextSize = 18 };
        canvas.DrawText("Native Windows WinUI 3  |  Native Android Jetpack Compose  |  ESC/POS Thermal", 462, 310, descPaint);

        var swatches = new (string Label, SKColor Color)[]
        {
            ("#0F172A", ObsidianSlate),
            ("#1E293B", MidnightNavy),
            ("#D4AF37", WarmGold),
            ("#F3D37A", ChampagneGold),
            ("#F8FAFC", CrispIvory)
        };

        for (var i = 0; i < swatches.Length; i++)
        {
            var sx = 462 + (i * 126);
            const float sy = 356;
            using var swatchPaint = new SKPaint { IsAntialias = true, Color = swatches[i].Color };
            canvas.DrawRoundRect(new SKRoundRect(new SKRect(sx, sy, sx + 106, sy + 56), 10, 10), swatchPaint);
            canvas.DrawRoundRect(new SKRoundRect(new SKRect(sx, sy, sx + 106, sy + 56), 10, 10), border);
            using var lblPaint = new SKPaint { IsAntialias = true, Color = MutedSlate, Typeface = boldFace, TextSize = 14 };
            canvas.DrawText(swatches[i].Label, sx + 14, sy + 78, lblPaint);
        }

        // Small thermal preview card bottom-right
        using var thermalBg = new SKPaint { IsAntialias = true, Color = SKColors.White };
        canvas.DrawRoundRect(new SKRoundRect(new SKRect(84, 468, 404, 570), 12, 12), thermalBg);
        canvas.Save();
        canvas.Translate(102, 476);
        DrawCrestGeometry(canvas, 86, monochromeBlack: true);
        canvas.Restore();
        using var blackPaint = new SKPaint { IsAntialias = false, Color = SKColors.Black, Typeface = boldFace, TextSize = 26 };
        DrawSpacedText(canvas, "PINNACLE", 204, 526, blackPaint, 3f);
        using var receiptSub = new SKPaint { IsAntialias = false, Color = SKColors.Black, Typeface = boldFace, TextSize = 12 };
        canvas.DrawText("1-BIT ESC/POS THERMAL", 204, 548, receiptSub);

        SavePng(surface, outputPath);
    }

    private static void GenerateThermalMonochromeAsset(string pngPath, string escPosBinPath)
    {
        const int width = 384;
        const int height = 128;

        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.Save();
            canvas.Translate(20, 12);
            DrawCrestGeometry(canvas, 104, monochromeBlack: true);
            canvas.Restore();

            using var boldFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            using var wordPaint = new SKPaint { IsAntialias = false, Color = SKColors.Black, Typeface = boldFace, TextSize = 36 };
            DrawSpacedText(canvas, "PINNACLE", 140, 74, wordPaint, 4f);

            using var subPaint = new SKPaint { IsAntialias = false, Color = SKColors.Black, Typeface = boldFace, TextSize = 13 };
            DrawSpacedText(canvas, "HOSPITALITY OS", 142, 98, subPaint, 2f);
        }

        // Strict threshold to pure black/white pixels
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var px = bitmap.GetPixel(x, y);
                var luminance = (0.299 * px.Red) + (0.587 * px.Green) + (0.114 * px.Blue);
                bitmap.SetPixel(x, y, luminance < 160 ? SKColors.Black : SKColors.White);
            }
        }

        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        using (var fs = File.Open(pngPath, FileMode.Create, FileAccess.Write))
        {
            data.SaveTo(fs);
        }

        // Encode ESC/POS GS v 0 raster bit image (1D 76 30 m xL xH yL yH [data])
        var widthBytes = width / 8; // 48 bytes per row
        var payload = new byte[8 + (widthBytes * height)];
        payload[0] = 0x1D; // GS
        payload[1] = 0x76; // 'v'
        payload[2] = 0x30; // '0'
        payload[3] = 0x00; // Normal mode
        payload[4] = (byte)(widthBytes & 0xFF);
        payload[5] = (byte)((widthBytes >> 8) & 0xFF);
        payload[6] = (byte)(height & 0xFF);
        payload[7] = (byte)((height >> 8) & 0xFF);

        var offset = 8;
        for (var y = 0; y < height; y++)
        {
            for (var bx = 0; bx < widthBytes; bx++)
            {
                byte packed = 0;
                for (var bit = 0; bit < 8; bit++)
                {
                    var px = bitmap.GetPixel((bx * 8) + bit, y);
                    if (px.Red < 128)
                    {
                        packed |= (byte)(1 << (7 - bit));
                    }
                }
                payload[offset++] = packed;
            }
        }

        File.WriteAllBytes(escPosBinPath, payload);
    }

    private static void GenerateMultiSizeIco(string outputPath, int[] sizes)
    {
        var frames = new List<(int Size, byte[] PngBytes)>();
        foreach (var size in sizes)
        {
            using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            DrawSquircleBackground(canvas, size, roundedSquircle: true);
            DrawCrestGeometry(canvas, size, monochromeBlack: false);
            using var img = surface.Snapshot();
            using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
            frames.Add((size, encoded.ToArray()));
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        // ICONDIR header
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // type 1 = icon
        bw.Write((ushort)frames.Count);

        var dataOffset = 6 + (16 * frames.Count);
        foreach (var (size, pngBytes) in frames)
        {
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0); // color count
            bw.Write((byte)0); // reserved
            bw.Write((ushort)1); // planes
            bw.Write((ushort)32); // bpp
            bw.Write((uint)pngBytes.Length);
            bw.Write((uint)dataOffset);
            dataOffset += pngBytes.Length;
        }

        foreach (var (_, pngBytes) in frames)
        {
            bw.Write(pngBytes);
        }

        bw.Flush();
        File.WriteAllBytes(outputPath, ms.ToArray());
    }

    private static void DrawSpacedText(SKCanvas canvas, string text, float x, float y, SKPaint paint, float letterSpacing)
    {
        var cursorX = x;
        foreach (var ch in text)
        {
            var s = ch.ToString();
            canvas.DrawText(s, cursorX, y, paint);
            cursorX += paint.MeasureText(s) + letterSpacing;
        }
    }

    private static void SavePng(SKSurface surface, string outputPath)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Open(outputPath, FileMode.Create, FileAccess.Write);
        data.SaveTo(fs);
    }
}
