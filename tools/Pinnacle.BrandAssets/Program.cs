/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 */

using System.Text;
using SkiaSharp;

namespace Pinnacle.BrandAssets;

internal static class Program
{
    private static readonly SKColor BgTop = SKColor.Parse("#111827");
    private static readonly SKColor BgMid = SKColor.Parse("#090E1A");
    private static readonly SKColor BgBot = SKColor.Parse("#04070E");
    private static readonly SKColor WhiteStart = SKColor.Parse("#FFFFFF");
    private static readonly SKColor WhiteEnd = SKColor.Parse("#CBD5E1");
    private static readonly SKColor MintGlow = SKColor.Parse("#34D399");
    private static readonly SKColor Emerald = SKColor.Parse("#10B981");
    private static readonly SKColor DeepJade = SKColor.Parse("#059669");
    private static readonly SKColor WarmSpark = SKColor.Parse("#F59E0B");
    private static readonly SKColor MutedSlate = SKColor.Parse("#94A3B8");

    public static int Main(string[] args)
    {
        var repoRoot = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

        var distDir = Path.Combine(repoRoot, "brand", "dist");
        Directory.CreateDirectory(distDir);

        GenerateMultiSizeIco(Path.Combine(distDir, "AppIcon.ico"), new[] { 16, 24, 32, 48, 64, 128, 256 });
        GenerateSquareIcon(Path.Combine(distDir, "favicon-32.png"), 32, true);
        GenerateSquareIcon(Path.Combine(distDir, "icon-192.png"), 192, true);
        GenerateSquareIcon(Path.Combine(distDir, "icon-512.png"), 512, true);
        GenerateWideBanner(Path.Combine(distDir, "splash-620x300.png"), 620, 300);
        GenerateThermalMonochromeAsset(
            Path.Combine(distDir, "thermal-logo-384x128.png"),
            Path.Combine(distDir, "thermal-logo-384x128.escpos.bin"));
        GenerateBrandSheet(Path.Combine(distDir, "pinnacle-v2-brand-sheet.png"));

        Console.WriteLine($"Generated PINNACLE V2 brand assets in: {distDir}");
        return 0;
    }

    private static void DrawTileBackground(SKCanvas canvas, float size, bool rounded)
    {
        var scale = size / 1024f;
        canvas.Save();
        canvas.Scale(scale, scale);

        using var bg = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(1024, 1024),
                new[] { BgTop, BgMid, BgBot }, new[] { 0f, 0.55f, 1f }, SKShaderTileMode.Clamp)
        };
        var rect = rounded ? new SKRect(24, 24, 1000, 1000) : new SKRect(0, 0, 1024, 1024);
        var rad = rounded ? 228f : 0f;
        canvas.DrawRoundRect(new SKRoundRect(rect, rad, rad), bg);

        using var stroke = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(4f, 5f),
            Color = Emerald.WithAlpha(84)
        };
        var inRect = rounded ? new SKRect(44, 44, 980, 980) : new SKRect(20, 20, 1004, 1004);
        canvas.DrawRoundRect(new SKRoundRect(inRect, rounded ? 208f : 20f, rounded ? 208f : 20f), stroke);
        canvas.Restore();
    }

    private static void DrawMonogram(SKCanvas canvas, float size, bool monoBlack)
    {
        var scale = size / 1024f;
        canvas.Save();
        canvas.Scale(scale, scale);

        using var stemPaint = new SKPaint { IsAntialias = !monoBlack, Style = SKPaintStyle.Fill };
        using var bowlPaint = new SKPaint { IsAntialias = !monoBlack, Style = SKPaintStyle.Fill };
        using var dotPaint = new SKPaint { IsAntialias = !monoBlack, Style = SKPaintStyle.Fill };

        if (monoBlack)
        {
            stemPaint.Color = SKColors.Black;
            bowlPaint.Color = SKColors.Black;
            dotPaint.Color = SKColors.Black;
        }
        else
        {
            stemPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(272, 192), new SKPoint(392, 832),
                new[] { WhiteStart, WhiteEnd }, SKShaderTileMode.Clamp);
            bowlPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(392, 224), new SKPoint(812, 644),
                new[] { MintGlow, Emerald, DeepJade }, new[] { 0f, 0.55f, 1f }, SKShaderTileMode.Clamp);
            dotPaint.Color = WarmSpark;
        }

        using var stem = new SKPath();
        stem.MoveTo(272, 288);
        stem.LineTo(392, 192);
        stem.LineTo(392, 832);
        stem.LineTo(272, 832);
        stem.Close();
        canvas.DrawPath(stem, stemPaint);

        using var bowl = new SKPath();
        bowl.MoveTo(392, 224);
        bowl.LineTo(598, 224);
        bowl.CubicTo(736, 224, 812, 312, 812, 434);
        bowl.CubicTo(812, 556, 736, 644, 598, 644);
        bowl.LineTo(444, 644);
        bowl.LineTo(444, 528);
        bowl.LineTo(584, 528);
        bowl.CubicTo(652, 528, 692, 490, 692, 434);
        bowl.CubicTo(692, 378, 652, 340, 584, 340);
        bowl.LineTo(392, 340);
        bowl.Close();
        canvas.DrawPath(bowl, bowlPaint);

        canvas.DrawCircle(520, 434, 44, dotPaint);
        canvas.Restore();
    }

    private static void GenerateSquareIcon(string path, int px, bool rounded)
    {
        using var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        DrawTileBackground(surface.Canvas, px, rounded);
        DrawMonogram(surface.Canvas, px, false);
        SavePng(surface, path);
    }

    private static void GenerateWideBanner(string path, int w, int h)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        using var bg = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h),
                new[] { BgTop, BgMid, BgBot }, new[] { 0f, 0.55f, 1f }, SKShaderTileMode.Clamp)
        };
        c.DrawRect(0, 0, w, h, bg);
        var markSize = h * 0.64f;
        var markY = (h - markSize) / 2f;
        c.Save();
        c.Translate(w * 0.09f, markY);
        DrawTileBackground(c, markSize, true);
        DrawMonogram(c, markSize, false);
        c.Restore();

        using var tf = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var tp = new SKPaint { IsAntialias = true, Color = WhiteStart, Typeface = tf, TextSize = h * 0.23f };
        c.DrawText("PINNACLE", w * 0.09f + markSize + w * 0.05f, h * 0.50f, tp);
        using var sp = new SKPaint { IsAntialias = true, Color = Emerald, Typeface = tf, TextSize = h * 0.075f };
        c.DrawText("HOSPITALITY & POS CLOUD v2", w * 0.09f + markSize + w * 0.052f, h * 0.64f, sp);
        SavePng(surface, path);
    }

    private static void GenerateBrandSheet(string path)
    {
        const int w = 1200, h = 630;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        using var bg = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h),
                new[] { BgTop, BgMid, BgBot }, new[] { 0f, 0.5f, 1f }, SKShaderTileMode.Clamp)
        };
        c.DrawRect(0, 0, w, h, bg);
        c.Save();
        c.Translate(84, 145);
        DrawTileBackground(c, 320, true);
        DrawMonogram(c, 320, false);
        c.Restore();

        using var tf = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var tPaint = new SKPaint { IsAntialias = true, Color = WhiteStart, Typeface = tf, TextSize = 68 };
        c.DrawText("PINNACLE", 460, 250, tPaint);
        using var sPaint = new SKPaint { IsAntialias = true, Color = MintGlow, Typeface = tf, TextSize = 22 };
        c.DrawText("ARCHITECTURAL MONOGRAM  •  HOSPITALITY SAAS V2", 462, 294, sPaint);

        var swatches = new (string Hex, SKColor Col)[]
        {
            ("#090E1A", BgMid),
            ("#10B981", Emerald),
            ("#34D399", MintGlow),
            ("#F59E0B", WarmSpark),
            ("#FFFFFF", WhiteStart)
        };
        for (var i = 0; i < swatches.Length; i++)
        {
            var x = 462 + i * 126;
            using var p = new SKPaint { IsAntialias = true, Color = swatches[i].Col };
            using var b = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = Emerald.WithAlpha(110) };
            c.DrawRoundRect(new SKRoundRect(new SKRect(x, 345, x + 106, 405), 10, 10), p);
            c.DrawRoundRect(new SKRoundRect(new SKRect(x, 345, x + 106, 405), 10, 10), b);
            using var lp = new SKPaint { IsAntialias = true, Color = MutedSlate, Typeface = tf, TextSize = 14 };
            c.DrawText(swatches[i].Hex, x + 14, 428, lp);
        }
        SavePng(surface, path);
    }

    private static void GenerateThermalMonochromeAsset(string pngPath, string binPath)
    {
        const int w = 384, h = 128;
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.White);
            c.Save();
            c.Translate(18, 12);
            DrawMonogram(c, 104, true);
            c.Restore();
            using var tf = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            using var tp = new SKPaint { IsAntialias = false, Color = SKColors.Black, Typeface = tf, TextSize = 36 };
            c.DrawText("PINNACLE", 140, 74, tp);
            using var sp = new SKPaint { IsAntialias = false, Color = SKColors.Black, Typeface = tf, TextSize = 13 };
            c.DrawText("HOSPITALITY POS", 142, 98, sp);
        }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                bmp.SetPixel(x, y, bmp.GetPixel(x, y).Red < 160 ? SKColors.Black : SKColors.White);
        using (var img = SKImage.FromBitmap(bmp))
        using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
        using (var fs = File.Open(pngPath, FileMode.Create, FileAccess.Write))
            data.SaveTo(fs);

        var widthBytes = w / 8;
        var payload = new byte[8 + widthBytes * h];
        payload[0] = 0x1D; payload[1] = 0x76; payload[2] = 0x30; payload[3] = 0x00;
        payload[4] = (byte)(widthBytes & 0xFF); payload[5] = (byte)((widthBytes >> 8) & 0xFF);
        payload[6] = (byte)(h & 0xFF); payload[7] = (byte)((h >> 8) & 0xFF);
        var off = 8;
        for (var y = 0; y < h; y++)
            for (var bx = 0; bx < widthBytes; bx++)
            {
                byte packed = 0;
                for (var bit = 0; bit < 8; bit++)
                    if (bmp.GetPixel(bx * 8 + bit, y).Red < 128) packed |= (byte)(1 << (7 - bit));
                payload[off++] = packed;
            }
        File.WriteAllBytes(binPath, payload);
    }

    private static void GenerateMultiSizeIco(string path, int[] sizes)
    {
        var frames = new List<(int Size, byte[] Bytes)>();
        foreach (var size in sizes)
        {
            using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            DrawTileBackground(surface.Canvas, size, true);
            DrawMonogram(surface.Canvas, size, false);
            using var img = surface.Snapshot();
            using var enc = img.Encode(SKEncodedImageFormat.Png, 100);
            frames.Add((size, enc.ToArray()));
        }
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)frames.Count);
        var offset = 6 + 16 * frames.Count;
        foreach (var (sz, b) in frames)
        {
            bw.Write((byte)(sz >= 256 ? 0 : sz)); bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)0); bw.Write((byte)0); bw.Write((ushort)1); bw.Write((ushort)32);
            bw.Write((uint)b.Length); bw.Write((uint)offset);
            offset += b.Length;
        }
        foreach (var (_, b) in frames) bw.Write(b);
        bw.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void SavePng(SKSurface surface, string path)
    {
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Open(path, FileMode.Create, FileAccess.Write);
        data.SaveTo(fs);
    }
}
