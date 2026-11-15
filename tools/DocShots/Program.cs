// Regenerates docs/images/*.png from the real SR510 Label UI, rendered off-screen (nothing appears on the desktop).
// Usage: dotnet run --project tools/DocShots -- docs/images
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sr510.Core;
using Sr510.Label;
using Sr510.Label.Model;
using Sr510.Label.Rendering;

var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "docs/images");
Directory.CreateDirectory(outDir);

var thread = new Thread(() =>
{
    try { new Shots(outDir).Run(); }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.Exit(1); }
    Environment.Exit(0); // skip the "save changes?" prompt on close
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();

sealed class Shots(string outDir)
{
    const double Scale = 1.5;                                  // 144 dpi output
    static readonly Color CalloutColor = Color.FromRgb(0xF0, 0x5A, 0x28);
    static readonly Typeface Ui = new(new FontFamily("Segoe UI Variable Text, Yu Gothic UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface UiBold = new(new FontFamily("Segoe UI Variable Text, Yu Gothic UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    MainWindow _w = null!;
    MainViewModel _vm = null!;
    FrameworkElement _root = null!;

    public void Run()
    {
        var app = new App();
        app.InitializeComponent();
        _w = new MainWindow { Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false, Width = 1200, Height = 680 };
        _w.Show();
        _vm = (MainViewModel)_w.DataContext;
        _root = (FrameworkElement)_w.Content;
        Pump(3500); // let the startup printer check finish, then show a fixed status
        FixStatus();

        // ---------- 1. overview
        var doc = SampleOffice();
        _vm.LoadDocument(doc);
        Pump(); LayOutLeftToRight(doc); FixStatus();
        _vm.Zoom = 1.5;
        _vm.Selected = null;
        Shot("main-overview", [
            Group(Children("CommandBarLeft", 0, 3)),
            Group(Children("CommandBarLeft", 5, 7)),
            Group(Children("CommandBarLeft", 9, 10)),
            Group(Children("CommandBarRight", 0, 1)),
            Group(Children("CommandBarRight", 3, 5)),
            Group(Named("CanvasScroll")),
            Group(Named("ZoomBar")),
            Group(Named("PropsCard")),
            Group(Named("StatusBar")),
        ]);
        Shot("main-plain", []);

        // ---------- 2. text panel
        _vm.Selected = doc.Elements[1];
        Pump();
        var props = Named("PropsCard");
        Shot("panel-text", [
            Group(Find<TextBox>(props, t => t.AcceptsReturn)),
            Group(Find<Slider>(props)),
            Group(Find<UniformGrid>(props, g => g.Children.OfType<Button>().Any(b => (b.Content as string) == "全高"))),
            Group(Find<ComboBox>(props, c => c.DisplayMemberPath == "Display")),
            Group(Parent(Find<ToggleButton>(props, t => (t.ToolTip as string) == "太字"))),
            Group(PositionRow(props)),
            Group(Find<UniformGrid>(props, g => g.Children.OfType<Button>().Any(b => (b.ToolTip as string)?.StartsWith("複製") == true))),
        ]);

        // ---------- 3. code panel
        _vm.Selected = doc.Elements[2];
        Pump();
        Shot("panel-code", [
            Group(Find<ComboBox>(props)),
            Group(Find<TextBox>(props)),
            Group(FindAll<Slider>(props).First()),
        ]);

        // ---------- 4. image panel
        var logoDoc = SampleLogo();
        _vm.LoadDocument(logoDoc);
        Pump(); LayOutLeftToRight(logoDoc); FixStatus();
        _vm.Selected = logoDoc.Elements[0];
        Pump();
        Shot("panel-image", [
            Group(Find<Image>(props, i => i.Name != "PreviewImage")),
            Group(Find<Button>(props, b => (b.Content as string) == "変更…")),
            Group(FindAll<Slider>(props).First()),
            Group(FindAll<Slider>(props).Last()),
        ]);

        // ---------- 5. label examples (dot previews)
        Example("example-simple", d =>
        {
            d.TapeWidthMm = 9;
            d.Elements.Add(new TextElement { Text = "第2会議室", SizeDots = 53, X = 14 });
        });
        Example("example-mixed", d =>
        {
            d.TapeWidthMm = 12;
            d.Elements.Add(new TextElement { Text = "総務部", SizeDots = 72, X = 14 });
            d.Elements.Add(new TextElement { Text = "内線 1234\n備品 No.0123", SizeDots = 34, Bold = false });
        });
        Example("example-asset", d =>
        {
            d.TapeWidthMm = 18;
            d.Elements.Add(new CodeElement { Content = "https://example.com/asset/PC-0123", ModuleDots = 3, X = 14 });
            d.Elements.Add(new TextElement { Text = "PC-0123", SizeDots = 53 });
            d.Elements.Add(new TextElement { Text = "管理: 総務部  購入 2026/04", SizeDots = 22, Bold = false });
        }, stackLastUnderPrevious: true);
        Example("example-barcode", d =>
        {
            d.TapeWidthMm = 12;
            d.Elements.Add(new CodeElement { CodeKind = CodeKind.Code128, Content = "A0123456", ModuleDots = 2, HeightDots = 50, X = 14 });
            d.Elements.Add(new TextElement { Text = "A0123456", SizeDots = 18, Bold = false });
        }, stackLastUnderPrevious: true, centerUnder: true);
        Example("example-logo", d =>
        {
            d.TapeWidthMm = 12;
            d.Elements.Add(new ImageElement { ImageBase64 = Logo(), FileName = "logo.png", HeightDots = 72, X = 14 });
            d.Elements.Add(new TextElement { Text = "SAMPLE 株式会社", SizeDots = 40 });
        });
        Example("example-small", d =>
        {
            d.TapeWidthMm = 12;
            d.Elements.Add(new TextElement { Text = "小さい文字 14ドット（約2mm）", SizeDots = 14, Bold = false, X = 14 });
            d.Elements.Add(new TextElement { Text = "小さい文字 18ドット（約2.5mm）", SizeDots = 18, Bold = false });
            d.Elements.Add(new TextElement { Text = "24ドット（約3.4mm）", SizeDots = 24, Bold = false });
        }, stackAll: true);

        Console.WriteLine("done: " + outDir);
    }

    // ------------------------------------------------------------------ sample documents

    static LabelDocument SampleOffice()
    {
        var d = new LabelDocument { TapeWidthMm = 12 };
        d.Elements.Add(new TextElement { Text = "総務部", SizeDots = 72, X = 14 });
        d.Elements.Add(new TextElement { Text = "内線 1234\n備品 No.0123", SizeDots = 34, Bold = false });
        d.Elements.Add(new CodeElement { Content = "https://example.com/asset/0123", ModuleDots = 2 });
        return d;
    }

    static LabelDocument SampleLogo()
    {
        var d = new LabelDocument { TapeWidthMm = 12 };
        d.Elements.Add(new ImageElement { ImageBase64 = Logo(), FileName = "logo.png", HeightDots = 72, X = 14 });
        d.Elements.Add(new TextElement { Text = "SAMPLE 株式会社", SizeDots = 40 });
        return d;
    }

    /// <summary>Places elements left to right with 2 mm gaps, each centred across the tape.</summary>
    static void LayOut(LabelDocument d, bool stackLastUnderPrevious = false, bool stackAll = false, bool centerUnder = false)
    {
        int tape = LabelRenderer.TapeFor(d).Dots;
        int x = d.Elements.Count > 0 ? d.Elements[0].X : 14;
        if (stackAll)
        {
            int y = 0;
            foreach (var e in d.Elements) { var img = LabelRenderer.RenderElement(e); e.X = x; e.Y = y; y += img.Height + 2; }
            return;
        }
        for (int i = 0; i < d.Elements.Count; i++)
        {
            var e = d.Elements[i];
            var img = LabelRenderer.RenderElement(e);
            bool under = stackLastUnderPrevious && i == d.Elements.Count - 1 && i > 0;
            if (under)
            {
                var prev = d.Elements[i - 1];
                var pimg = LabelRenderer.RenderElement(prev);
                e.X = centerUnder ? prev.X + (pimg.Width - img.Width) / 2 : prev.X;
                // put the previous one at the top and this one right below it
                int total = pimg.Height + img.Height + 2;
                prev.Y = (tape - total) / 2;
                e.Y = prev.Y + pimg.Height + 2;
                continue;
            }
            e.X = x;
            e.Y = (tape - img.Height) / 2;
            x += img.Width + TapeSpec.MmToRows(2);
        }
    }

    void LayOutLeftToRight(LabelDocument d) { LayOut(d); Pump(); }

    // ------------------------------------------------------------------ capture

    void FixStatus()
    {
        _vm.PrinterState = "Ok";
        _vm.PrinterStatus = "SR510 接続中 · 12mm テープ · 待機中";
        _vm.Progress = "";
    }

    void Shot(string name, IReadOnlyList<Rect> callouts)
    {
        Pump(600);
        double titleH = 34;
        double w = _root.ActualWidth, h = _root.ActualHeight + titleH;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = _w.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.WhiteSmoke;
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            DrawTitleBar(dc, w, titleH);
            dc.PushTransform(new TranslateTransform(0, titleH));
            // render the window content 1:1 (a VisualBrush would rescale to the content's overflow bounds)
            var content = new RenderTargetBitmap((int)Math.Ceiling(_root.ActualWidth * Scale), (int)Math.Ceiling(_root.ActualHeight * Scale),
                96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
            content.Render(_root);
            dc.DrawImage(content, new Rect(0, 0, _root.ActualWidth, _root.ActualHeight));
            for (int i = 0; i < callouts.Count; i++) DrawCallout(dc, callouts[i], i + 1);
            dc.Pop();
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 1), new Rect(0.5, 0.5, w - 1, h - 1));
        }
        Save(dv, w, h, name);
    }

    void DrawTitleBar(DrawingContext dc, double w, double h)
    {
        var icon = BitmapFrame.Create(new Uri("pack://application:,,,/SR510Label;component/Assets/app.ico"));
        dc.DrawImage(icon, new Rect(12, (h - 18) / 2, 18, 18));
        dc.DrawText(Text(_vm.WindowTitle, 12, Brushes.Black), new Point(40, (h - 16) / 2));
        var glyphs = new Typeface("Segoe Fluent Icons");
        double x = w - 140;
        foreach (var g in new[] { "", "", "" })
        {
            dc.DrawText(new FormattedText(g, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, glyphs, 10, Brushes.Black, 1.0),
                new Point(x + 18, (h - 10) / 2));
            x += 46;
        }
    }

    void DrawCallout(DrawingContext dc, Rect r, int n)
    {
        if (r.IsEmpty) return;
        var brush = new SolidColorBrush(CalloutColor);
        r.Inflate(4, 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(18, CalloutColor.R, CalloutColor.G, CalloutColor.B)),
            new Pen(brush, 2.2), r, 6, 6);
        var c = new Point(Math.Max(13, r.Left), Math.Max(13, r.Top));
        dc.DrawEllipse(brush, new Pen(Brushes.White, 2), c, 12, 12);
        var t = Text(n.ToString(CultureInfo.InvariantCulture), 13, Brushes.White, bold: true);
        dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
    }

    void Example(string name, Action<LabelDocument> build, bool stackLastUnderPrevious = false, bool stackAll = false, bool centerUnder = false)
    {
        var d = new LabelDocument();
        build(d);
        LayOut(d, stackLastUnderPrevious, stackAll, centerUnder);
        var r = LabelRenderer.Render(d);
        const double k = 3; // dots → output pixels (before Scale)
        double tapeDots = r.Tape.WidthMm * TapeSpec.Dpi / 25.4;
        double m = (tapeDots - r.Tape.Dots) / 2;
        double w = r.Bitmap.Width * k + 40, h = tapeDots * k + 40;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)), null, new Rect(0, 0, w, h));
            var tape = new Rect(20, 20, r.Bitmap.Width * k, tapeDots * k);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xE6, 0xE7, 0xEA)), null, tape, 3, 3);
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            dc.DrawImage(LabelRenderer.ToBitmapSource(r.Bitmap), new Rect(20, 20 + m * k, r.Bitmap.Width * k, r.Tape.Dots * k));
        }
        Save(dv, w, h, name);
    }

    void Save(Visual v, double w, double h, string name)
    {
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * Scale), (int)Math.Ceiling(h * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        rtb.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(outDir, name + ".png"));
        enc.Save(fs);
        Console.WriteLine($"{name}.png  {rtb.PixelWidth}x{rtb.PixelHeight}");
    }

    // ------------------------------------------------------------------ element lookup

    static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var cc in Descendants(c)) yield return cc;
        }
    }

    static IEnumerable<T> FindAll<T>(DependencyObject scope, Func<T, bool>? pred = null) where T : FrameworkElement =>
        Descendants(scope).OfType<T>().Where(e => e.IsVisible && (pred == null || pred(e)));

    static T Find<T>(DependencyObject scope, Func<T, bool>? pred = null) where T : FrameworkElement =>
        FindAll(scope, pred).FirstOrDefault() ?? throw new InvalidOperationException($"{typeof(T).Name} not found");

    static FrameworkElement Parent(FrameworkElement e) => (FrameworkElement)VisualTreeHelper.GetParent(e);

    FrameworkElement Named(string name) => (FrameworkElement)(_w.FindName(name) ?? throw new InvalidOperationException(name));

    IEnumerable<FrameworkElement> Children(string panel, int from, int to) =>
        ((Panel)Named(panel)).Children.Cast<FrameworkElement>().Skip(from).Take(to - from + 1);

    static IEnumerable<FrameworkElement> PositionRow(DependencyObject props)
    {
        var label = Find<TextBlock>(props, t => t.Text == "位置（ドット）");
        var panel = (Panel)VisualTreeHelper.GetParent(label);
        int i = panel.Children.IndexOf(label);
        return [label, (FrameworkElement)panel.Children[i + 1]];
    }

    Rect Group(FrameworkElement e) => Group([e]);

    Rect Group(IEnumerable<FrameworkElement> items)
    {
        var r = Rect.Empty;
        foreach (var e in items)
            r.Union(e.TransformToAncestor(_root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)));
        return r;
    }

    // ------------------------------------------------------------------ misc

    static FormattedText Text(string s, double size, Brush b, bool bold = false) =>
        new(s, CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight, bold ? UiBold : Ui, size, b, 1.0);

    static string Logo()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 200, 200));
            dc.DrawEllipse(Brushes.Black, null, new Point(100, 100), 96, 96);
            var house = new StreamGeometry();
            using (var g = house.Open())
            {
                g.BeginFigure(new Point(100, 38), true, true);
                g.LineTo(new Point(162, 96), true, false);
                g.LineTo(new Point(144, 96), true, false);
                g.LineTo(new Point(144, 158), true, false);
                g.LineTo(new Point(56, 158), true, false);
                g.LineTo(new Point(56, 96), true, false);
                g.LineTo(new Point(38, 96), true, false);
            }
            dc.DrawGeometry(Brushes.White, null, house);
            dc.DrawRectangle(Brushes.Black, null, new Rect(88, 118, 24, 40));
        }
        var rtb = new RenderTargetBitmap(200, 200, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    static void Pump(int ms = 400)
    {
        var f = new DispatcherFrame();
        var t = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (s, _) => { ((DispatcherTimer)s!).Stop(); f.Continue = false; }, Dispatcher.CurrentDispatcher);
        t.Start();
        Dispatcher.PushFrame(f);
    }
}
