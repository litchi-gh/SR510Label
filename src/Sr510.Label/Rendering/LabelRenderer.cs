using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sr510.Core;
using Sr510.Label.Model;
using ZXing;
using ZXing.QrCode.Internal;

namespace Sr510.Label.Rendering;

public sealed record ElementBounds(LabelElement Element, int X, int Y, int Width, int Height)
{
    public bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
}

public sealed record RenderResult(LabelBitmap Bitmap, TapeSpec Tape, IReadOnlyList<string> Warnings, IReadOnlyList<ElementBounds> Bounds)
{
    public double LengthMm => Bitmap.Width * 25.4 / TapeSpec.Dpi;
}

/// <summary>1-bit image of one element. Ink[y, x] = true means black.</summary>
public sealed record ElementImage(bool[,] Ink, IReadOnlyList<string> Warnings)
{
    public int Width => Ink.GetLength(1);
    public int Height => Ink.GetLength(0);
}

/// <summary>
/// Renders a <see cref="LabelDocument"/> at the printer's native resolution (180 dpi, 1 bit).
/// Must run on a WPF (STA) thread. Element images are cached so that moving elements is cheap.
/// </summary>
public static class LabelRenderer
{
    const string InkReference = "あ漢AÅgjy|"; // sizes text so ascenders/descenders of any string fit the line
    // Small text: grayscale rendering with a dark-biased threshold keeps thin strokes (chosen by comparing
    // Display/Ideal × aliased/grayscale at 10–16 dots; this was clearly the most legible).
    const int SmallTextDots = 24;
    const int SmallTextThreshold = 180;

    static readonly Dictionary<string, ElementImage> Cache = new();


    public static TapeSpec TapeFor(LabelDocument doc) => TapeSpec.ForWidth(doc.TapeWidthMm) ?? TapeSpec.ForWidth(12)!;

    public static RenderResult Render(LabelDocument doc)
    {
        var tape = TapeFor(doc);
        int h = tape.Dots;
        var warnings = new List<string>();
        var bounds = new List<ElementBounds>();
        var images = new List<(ElementBounds B, ElementImage Img)>();

        foreach (var el in doc.Elements)
        {
            var img = RenderElement(el);
            var b = new ElementBounds(el, el.X, el.Y, img.Width, img.Height);
            bounds.Add(b);
            images.Add((b, img));
            warnings.AddRange(img.Warnings);
            if (b.Y < 0 || b.Y + b.Height > h)
                warnings.Add($"{Describe(el)} がテープの幅からはみ出しています（はみ出た部分は印刷されません）");
        }

        int contentRight = bounds.Count == 0 ? 0 : bounds.Max(b => b.X + b.Width);
        int width = bounds.Count == 0
            ? TapeSpec.MmToRows(20)
            : contentRight + TapeSpec.MmToRows(doc.EndMarginMm);
        if (doc.FixedLength)
        {
            width = Math.Max(1, TapeSpec.MmToRows(doc.LengthMm));
            if (contentRight > width) warnings.Add("内容が指定の長さを超えています（はみ出た部分は印刷されません）");
        }

        var bmp = new LabelBitmap(Math.Max(1, width), h);
        foreach (var (b, img) in images)
            for (int y = 0; y < img.Height; y++)
            {
                int ty = b.Y + y;
                if (ty < 0 || ty >= h) continue;
                for (int x = 0; x < img.Width; x++)
                {
                    int tx = b.X + x;
                    if (tx >= 0 && tx < bmp.Width && img.Ink[y, x]) bmp[tx, ty] = true;
                }
            }
        return new RenderResult(bmp, tape, warnings.Distinct().ToList(), bounds);
    }

    public static string Describe(LabelElement el) => el switch
    {
        TextElement t => $"文字「{Shorten(t.Text)}」",
        CodeElement c => $"{c.CodeKind}「{Shorten(c.Content)}」",
        ImageElement i => $"画像「{i.FileName}」",
        _ => el.Kind,
    };

    static string Shorten(string s)
    {
        s = (s ?? "").Replace("\r", "").Replace('\n', ' ');
        return s.Length > 12 ? s[..12] + "…" : s;
    }

    public static ElementImage RenderElement(LabelElement el)
    {
        var key = el.RenderKey();
        if (Cache.TryGetValue(key, out var hit)) return hit;
        if (Cache.Count > 300) Cache.Clear();
        var warnings = new List<string>();
        var ink = el switch
        {
            TextElement t => RenderText(t),
            CodeElement c => RenderCode(c, warnings),
            ImageElement i => RenderImage(i, warnings),
            _ => null,
        } ?? new bool[8, 8];
        var r = new ElementImage(ink, warnings);
        Cache[key] = r;
        return r;
    }

    // ---------------------------------------------------------------- text

    static bool[,] RenderText(TextElement t)
    {
        int lineH = Math.Max(4, t.SizeDots);
        var lines = (t.Text ?? "").Replace("\r", "").Split('\n');
        var typeface = new Typeface(new FontFamily(t.FontFamily), FontStyles.Normal,
            t.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        bool small = lineH < SmallTextDots;
        const TextFormattingMode mode = TextFormattingMode.Ideal;

        var probe = Make(InkReference, typeface, 100, TextFormattingMode.Ideal);
        double size = 100 * lineH * 0.95 / Math.Max(1, probe.Extent);
        var reference = Make(InkReference, typeface, size, mode);
        double inkTop = reference.Height + reference.OverhangAfter - reference.Extent;
        double yOffset = (lineH - reference.Extent) / 2 - inkTop;

        var texts = lines.Select(s => Make(s, typeface, size, mode)).ToList();
        int w = Math.Max(lineH / 2, (int)Math.Ceiling(texts.Max(x => x.WidthIncludingTrailingWhitespace)) + 2);
        int h = lineH * lines.Length;

        return RenderVisual(w, h, dc =>
        {
            for (int i = 0; i < texts.Count; i++)
            {
                var ft = texts[i];
                double lw = ft.WidthIncludingTrailingWhitespace;
                double tx = t.Align switch
                {
                    TextAlign.Center => (w - lw) / 2,
                    TextAlign.Right => w - 1 - lw,
                    _ => 1,
                };
                dc.DrawText(ft, new Point(Math.Round(tx), Math.Round(i * lineH + yOffset)));
            }
        }, threshold: small ? SmallTextThreshold : 128, invert: false, aliasedText: !small);
    }

    static FormattedText Make(string s, Typeface tf, double size, TextFormattingMode mode) =>
        new(s, CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight, tf, size, Brushes.Black,
            null, mode, 1.0);

    // ---------------------------------------------------------------- QR / barcode

    static bool[,]? RenderCode(CodeElement c, List<string> warnings)
    {
        if (string.IsNullOrEmpty(c.Content)) { warnings.Add("QR・バーコードの内容が空です"); return null; }
        try
        {
            var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 };
            BarcodeFormat fmt;
            switch (c.CodeKind)
            {
                case CodeKind.QR:
                    fmt = BarcodeFormat.QR_CODE;
                    hints[EncodeHintType.CHARACTER_SET] = "UTF-8";
                    hints[EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.L;
                    break;
                case CodeKind.Code128: fmt = BarcodeFormat.CODE_128; break;
                case CodeKind.Code39: fmt = BarcodeFormat.CODE_39; break;
                default: fmt = BarcodeFormat.EAN_13; break;
            }
            var m = new MultiFormatWriter().encode(c.Content, fmt, 0, 0, hints);
            int module = Math.Max(1, c.ModuleDots);

            if (fmt == BarcodeFormat.QR_CODE)
            {
                if (module < 2) warnings.Add("QRコードのセルが1ドットだと読み取れない可能性があります（セルの大きさ 2 以上を推奨）");
                var r = new bool[m.Height * module, m.Width * module];
                for (int my = 0; my < m.Height; my++)
                    for (int mx = 0; mx < m.Width; mx++)
                        if (m[mx, my]) Fill(r, mx * module, my * module, module, module);
                return r;
            }
            else
            {
                int hgt = Math.Max(4, c.HeightDots);
                int quiet = 10 * module; // quiet zone on both sides
                var r = new bool[hgt, m.Width * module + quiet * 2];
                for (int mx = 0; mx < m.Width; mx++)
                    if (m[mx, 0]) Fill(r, quiet + mx * module, 0, module, hgt);
                return r;
            }
        }
        catch (Exception ex)
        {
            warnings.Add(c.CodeKind switch
            {
                CodeKind.JAN13 => "JANコードは数字12桁（または正しいチェックデジット付き13桁）で入力してください",
                CodeKind.Code39 => "Code39 に使えない文字が含まれています（英大文字・数字・一部記号のみ）",
                CodeKind.Code128 => "Code128 に使えない文字が含まれています（半角英数字・記号のみ）",
                _ => "QRコードを作れませんでした: " + ex.Message,
            });
            return null;
        }
    }

    static void Fill(bool[,] r, int x, int y, int w, int h)
    {
        for (int yy = Math.Max(0, y); yy < Math.Min(r.GetLength(0), y + h); yy++)
            for (int xx = Math.Max(0, x); xx < Math.Min(r.GetLength(1), x + w); xx++)
                r[yy, xx] = true;
    }

    // ---------------------------------------------------------------- image

    public static BitmapSource DecodeImage(string base64)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    static bool[,]? RenderImage(ImageElement e, List<string> warnings)
    {
        if (string.IsNullOrEmpty(e.ImageBase64)) { warnings.Add("画像が選ばれていません"); return null; }
        BitmapSource img;
        try { img = DecodeImage(e.ImageBase64); }
        catch (Exception ex) { warnings.Add("画像を読み込めませんでした: " + ex.Message); return null; }

        int h = Math.Max(1, e.HeightDots);
        int w = Math.Max(1, (int)Math.Round(img.PixelWidth * (double)h / img.PixelHeight));
        return RenderVisual(w, h, dc => dc.DrawImage(img, new Rect(0, 0, w, h)),
            threshold: e.Threshold, invert: e.Invert, aliasedText: false);
    }

    // ---------------------------------------------------------------- helpers

    static bool[,] RenderVisual(int w, int h, Action<DrawingContext> draw, int threshold, bool invert, bool aliasedText)
    {
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        TextOptions.SetTextRenderingMode(dv, aliasedText ? TextRenderingMode.Aliased : TextRenderingMode.Grayscale);
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            draw(dc);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var px = new byte[w * h * 4];
        rtb.CopyPixels(px, w * 4, 0);

        var r = new bool[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                double lum = 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
                bool black = lum < threshold;
                r[y, x] = invert ? !black : black;
            }
        return r;
    }

    /// <summary>Preview image: exactly the dots that will be printed (black on white).</summary>
    public static BitmapSource ToBitmapSource(LabelBitmap b)
    {
        var px = new byte[b.Width * b.Height];
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                px[y * b.Width + x] = b[x, y] ? (byte)0 : (byte)255;
        var bs = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Gray8, null, px, b.Width);
        bs.Freeze();
        return bs;
    }
}
