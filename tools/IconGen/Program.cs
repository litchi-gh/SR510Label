// Generates src/Sr510.Label/Assets/app.ico (multi-size, PNG entries) and a preview PNG.
// Usage: dotnet run --project tools/IconGen -- <output-dir>
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var outDir = args.Length > 0 ? args[0] : ".";
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

var t = new Thread(() =>
{
    var pngs = sizes.Select(s => (Size: s, Png: Encode(Draw(s)))).ToList();
    WriteIco(Path.Combine(outDir, "app.ico"), pngs);
    File.WriteAllBytes(Path.Combine(outDir, "app-256.png"), pngs.Last().Png);

    // preview sheet of all sizes
    var dv = new DrawingVisual();
    using (var dc = dv.RenderOpen())
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 720, 300));
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, new Rect(0, 150, 720, 150));
        double x = 10;
        foreach (var s in sizes)
        {
            var bmp = Draw(s);
            dc.DrawImage(bmp, new Rect(x, 140 - s / 2.0 - 60, s, s));
            dc.DrawImage(bmp, new Rect(x, 225 - s / 2.0, s, s));
            x += s + 12;
        }
    }
    var sheet = new RenderTargetBitmap(720, 300, 96, 96, PixelFormats.Pbgra32);
    sheet.Render(dv);
    File.WriteAllBytes(Path.Combine(outDir, "app-preview.png"), Encode(sheet));
});
t.SetApartmentState(ApartmentState.STA);
t.Start();
t.Join();

static BitmapSource Draw(int size)
{
    var dv = new DrawingVisual();
    double k = size / 256.0;
    bool tiny = size <= 24, small = size <= 40;
    using (var dc = dv.RenderOpen())
    {
        dc.PushTransform(new ScaleTransform(k, k));

        // tile
        var tile = new LinearGradientBrush(Color.FromRgb(0x5B, 0x9B, 0xFF), Color.FromRgb(0x22, 0x4F, 0xD8), 90);
        double inset = tiny ? 4 : 14;
        dc.DrawRoundedRectangle(tile, null, new Rect(inset, inset, 256 - inset * 2, 256 - inset * 2), 54, 54);
        // soft top highlight
        var hl = new LinearGradientBrush(Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);
        dc.DrawRoundedRectangle(hl, null, new Rect(inset, inset, 256 - inset * 2, 120), 54, 54);

        var ink = new SolidColorBrush(Color.FromRgb(0x14, 0x21, 0x3D));

        // printer slot (left)
        if (!tiny)
        {
            dc.DrawRoundedRectangle(ink, null, new Rect(34, 62, 62, 132), 20, 20);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x4F, 0x7A)), null, new Rect(74, 88, 10, 80), 4, 4);
        }

        // tape with notched (cut) right end
        double tx = tiny ? 34 : 79, ty = tiny ? 82 : 92, tw = tiny ? 190 : 147, th = tiny ? 92 : 72;
        var tape = new StreamGeometry();
        using (var g = tape.Open())
        {
            g.BeginFigure(new Point(tx, ty), true, true);
            g.LineTo(new Point(tx + tw, ty), true, false);
            g.LineTo(new Point(tx + tw - th * 0.28, ty + th / 2), true, false);
            g.LineTo(new Point(tx + tw, ty + th), true, false);
            g.LineTo(new Point(tx, ty + th), true, false);
        }
        dc.PushTransform(new TranslateTransform(0, tiny ? 0 : 6));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(60, 0, 0, 40)), null, tape); // shadow
        dc.Pop();
        dc.DrawGeometry(Brushes.White, null, tape);

        if (small)
        {
            // simple bars read better than glyphs at small sizes
            double bh = th * 0.2;
            dc.DrawRoundedRectangle(ink, null, new Rect(tx + th * 0.35, ty + th * 0.26, tw * 0.5, bh), bh / 2, bh / 2);
            dc.DrawRoundedRectangle(ink, null, new Rect(tx + th * 0.35, ty + th * 0.54, tw * 0.32, bh), bh / 2, bh / 2);
        }
        else
        {
            var ft = new FormattedText("Aa", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal), 54, ink, 1.0);
            dc.DrawText(ft, new Point(tx + 22, ty + (th - ft.Height) / 2));
        }

        // a little tape coming out below: second label line hint (only large)
        if (!small)
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), null, new Rect(79, 182, 92, 12), 6, 6);
        dc.Pop();
    }
    var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    rtb.Render(dv);
    return rtb;
}

static byte[] Encode(BitmapSource b)
{
    var e = new PngBitmapEncoder();
    e.Frames.Add(BitmapFrame.Create(b));
    using var ms = new MemoryStream();
    e.Save(ms);
    return ms.ToArray();
}

static void WriteIco(string path, List<(int Size, byte[] Png)> images)
{
    using var w = new BinaryWriter(File.Create(path));
    w.Write((short)0); w.Write((short)1); w.Write((short)images.Count);
    int offset = 6 + 16 * images.Count;
    foreach (var (s, png) in images)
    {
        w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((short)1); w.Write((short)32);
        w.Write(png.Length); w.Write(offset);
        offset += png.Length;
    }
    foreach (var (_, png) in images) w.Write(png);
}
