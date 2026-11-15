using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Sr510.Core;
using Sr510.Label.Model;
using Sr510.Label.Rendering;

namespace Sr510.Label;

public sealed record FontItem(string Name, string Display);

public partial class MainViewModel : ObservableObject
{
    const int MaxUndo = 50;
    const int MaxImportHeight = 400; // imported images are downscaled to this many pixels high

    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer _snapshotTimer;
    readonly Stack<string> _undo = new(), _redo = new();
    string _lastSnapshot = "";
    bool _suppressTracking;
    bool _renderPending;
    CancellationTokenSource? _cts;

    public double[] TapeWidths { get; } = TapeSpec.All.Select(t => t.WidthMm).ToArray();
    public CodeKind[] CodeKinds { get; } = Enum.GetValues<CodeKind>();
    public TextAlign[] Aligns { get; } = Enum.GetValues<TextAlign>();
    public IReadOnlyList<FontItem> Fonts { get; }

    [ObservableProperty] private LabelDocument _document = null!;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(DuplicateCommand), nameof(CenterVerticallyCommand), nameof(ReplaceImageCommand))]
    private LabelElement? _selected;
    [ObservableProperty] private BitmapSource? _preview;
    [ObservableProperty] private RenderResult? _lastRender;
    [ObservableProperty] private string _info = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarnings))] private string _warnings = "";
    [ObservableProperty] private string _printerStatus = "本体: 未確認";
    /// <summary>"Unknown", "Ok" or "Error" (drives the status light).</summary>
    [ObservableProperty] private string _printerState = "Unknown";
    [ObservableProperty] private string _progress = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(PrintCommand), nameof(RefreshStatusCommand), nameof(CancelCommand))]
    private bool _isBusy;
    [ObservableProperty] private int _copies = 1;
    [ObservableProperty] private double _zoom = 2;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WindowTitle))] private string? _filePath;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WindowTitle))] private bool _isDirty;

    public string WindowTitle =>
        $"{(IsDirty ? "● " : "")}{(FilePath == null ? "無題" : Path.GetFileNameWithoutExtension(FilePath))} - SR510 Label";

    public int TapeDots => LabelRenderer.TapeFor(Document).Dots;
    public bool HasWarnings => !string.IsNullOrEmpty(Warnings);

    [RelayCommand] void ZoomIn() => Zoom = Math.Min(8, Zoom + 1);
    [RelayCommand] void ZoomOut() => Zoom = Math.Max(1, Zoom - 1);

    [RelayCommand]
    static void About()
    {
        var asm = typeof(MainViewModel).Assembly;
        var version = asm.GetName().Version?.ToString(3) ?? "?";
        var copyright = (Attribute.GetCustomAttribute(asm, typeof(System.Reflection.AssemblyCopyrightAttribute))
            as System.Reflection.AssemblyCopyrightAttribute)?.Copyright ?? "";
        MessageBox.Show(
            $"SR510 Label  バージョン {version}\n\n" +
            "キングジム「テプラ」PRO SR510 を Windows 11 で使うための非公式アプリです。\n" +
            "本ソフトウェアはキングジム社とは関係がなく、同社の承認・保証を受けたものではありません。\n" +
            "「テプラ」「TEPRA」は株式会社キングジムの登録商標です。\n\n" +
            $"{copyright}\nMIT License\n\n" +
            "使用ライブラリ: ZXing.Net (Apache-2.0), CommunityToolkit.Mvvm (MIT)",
            "このアプリについて", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Raised after every re-render (the view redraws its selection overlay).</summary>
    public event Action? Rendered;

    public MainViewModel()
    {
        var ja = XmlLanguage.GetLanguage("ja-jp");
        Fonts = System.Windows.Media.Fonts.SystemFontFamilies
            .Select(f => new FontItem(f.Source, f.FamilyNames.TryGetValue(ja, out var n) ? n : f.Source))
            .OrderBy(f => f.Display.Any(c => c > 0x2E80) ? 0 : 1)   // Japanese fonts first
            .ThenBy(f => f.Display)
            .ToList();

        _snapshotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _snapshotTimer.Tick += (_, _) => TakeSnapshot();

        SetDocument(NewDocument(), path: null);
    }

    static LabelDocument NewDocument()
    {
        var doc = new LabelDocument();
        int dots = LabelRenderer.TapeFor(doc).Dots;
        doc.Elements.Add(new TextElement { Text = "テキスト", X = TapeSpec.MmToRows(2), SizeDots = dots * 3 / 4, Y = dots / 8 });
        return doc;
    }

    // ------------------------------------------------------------------ change tracking

    void SetDocument(LabelDocument doc, string? path, bool resetHistory = true)
    {
        if (Document != null) Detach(Document);
        Document = doc;
        Attach(doc);
        Selected = null;
        FilePath = path;
        if (resetHistory)
        {
            _undo.Clear(); _redo.Clear();
            _lastSnapshot = doc.ToJson();
            IsDirty = false;
        }
        OnPropertyChanged(nameof(TapeDots));
        RequestRender();
    }

    void Attach(LabelDocument doc)
    {
        doc.PropertyChanged += OnDocumentChanged;
        doc.Elements.CollectionChanged += OnElementsChanged;
        foreach (var e in doc.Elements) e.PropertyChanged += OnElementChanged;
    }

    void Detach(LabelDocument doc)
    {
        doc.PropertyChanged -= OnDocumentChanged;
        doc.Elements.CollectionChanged -= OnElementsChanged;
        foreach (var e in doc.Elements) e.PropertyChanged -= OnElementChanged;
    }

    void OnElementsChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null) foreach (LabelElement el in e.OldItems) el.PropertyChanged -= OnElementChanged;
        if (e.NewItems != null) foreach (LabelElement el in e.NewItems) el.PropertyChanged += OnElementChanged;
        Changed();
    }

    void OnDocumentChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LabelDocument.TapeWidthMm)) OnPropertyChanged(nameof(TapeDots));
        Changed();
    }

    void OnElementChanged(object? s, PropertyChangedEventArgs e) => Changed();

    void Changed()
    {
        RequestRender();
        if (_suppressTracking) return;
        IsDirty = true;
        _snapshotTimer.Stop();
        _snapshotTimer.Start();
    }

    void TakeSnapshot()
    {
        _snapshotTimer.Stop();
        var now = Document.ToJson();
        if (now == _lastSnapshot) return;
        _undo.Push(_lastSnapshot);
        if (_undo.Count > MaxUndo)
        {
            var keep = _undo.Take(MaxUndo).Reverse().ToList();
            _undo.Clear();
            foreach (var k in keep) _undo.Push(k);
        }
        _redo.Clear();
        _lastSnapshot = now;
    }

    void RestoreSnapshot(string json)
    {
        int selIndex = Selected == null ? -1 : Document.Elements.IndexOf(Selected);
        _suppressTracking = true;
        try { SetDocument(LabelDocument.FromJson(json), FilePath, resetHistory: false); }
        finally { _suppressTracking = false; }
        if (selIndex >= 0 && selIndex < Document.Elements.Count) Selected = Document.Elements[selIndex];
        _lastSnapshot = json;
        IsDirty = true;
    }

    [RelayCommand]
    void Undo()
    {
        TakeSnapshot();
        if (_undo.Count == 0) return;
        _redo.Push(_lastSnapshot);
        RestoreSnapshot(_undo.Pop());
    }

    [RelayCommand]
    void Redo()
    {
        TakeSnapshot();
        if (_redo.Count == 0) return;
        _undo.Push(_lastSnapshot);
        RestoreSnapshot(_redo.Pop());
    }

    // ------------------------------------------------------------------ rendering

    public void RequestRender()
    {
        if (_renderPending) return;
        _renderPending = true;
        _ui.BeginInvoke(DispatcherPriority.Render, () => { _renderPending = false; RenderNow(); });
    }

    void RenderNow()
    {
        try
        {
            var r = LabelRenderer.Render(Document);
            LastRender = r;
            Preview = LabelRenderer.ToBitmapSource(r.Bitmap);
            Info = $"長さ {r.LengthMm:0.0} mm   ·   印字幅 {r.Tape.Dots} ドット   ·   先頭に本体の余白 約10mm";
            Warnings = string.Join("　", r.Warnings);
        }
        catch (Exception ex)
        {
            Warnings = "表示できませんでした: " + ex.Message;
        }
        Rendered?.Invoke();
    }

    public ElementBounds? BoundsOf(LabelElement? el) => LastRender?.Bounds.FirstOrDefault(b => b.Element == el);

    public LabelElement? HitTest(double xDots, double yDots) =>
        LastRender?.Bounds.LastOrDefault(b => b.Contains(xDots, yDots))?.Element;

    // ------------------------------------------------------------------ elements

    int NextX()
    {
        var right = LastRender?.Bounds.Select(b => b.X + b.Width).DefaultIfEmpty(0).Max() ?? 0;
        return right == 0 ? TapeSpec.MmToRows(2) : right + TapeSpec.MmToRows(2);
    }

    void AddElement(LabelElement el)
    {
        Document.Elements.Add(el);
        Selected = el;
        RenderNow();
        CenterVertically();
    }

    [RelayCommand]
    void AddText()
    {
        int dots = TapeDots;
        AddElement(new TextElement { X = NextX(), SizeDots = Math.Max(10, dots / 2), Text = "テキスト" });
    }

    [RelayCommand]
    void AddCode() => AddElement(new CodeElement { X = NextX(), HeightDots = TapeDots, ModuleDots = 2 });

    [RelayCommand]
    void AddImage()
    {
        if (!PickImage(out var b64, out var name)) return;
        AddElement(new ImageElement { X = NextX(), ImageBase64 = b64, FileName = name, HeightDots = TapeDots });
    }

    bool CanEditSelected() => Selected != null;
    bool IsImageSelected() => Selected is ImageElement;

    [RelayCommand(CanExecute = nameof(IsImageSelected))]
    void ReplaceImage()
    {
        if (Selected is not ImageElement img || !PickImage(out var b64, out var name)) return;
        img.ImageBase64 = b64;
        img.FileName = name;
        img.ImageId = Guid.NewGuid().ToString("N");
    }

    static bool PickImage(out string base64, out string name)
    {
        base64 = name = "";
        var dlg = new OpenFileDialog
        {
            Filter = "画像 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
            Title = "画像を選ぶ",
        };
        if (dlg.ShowDialog() != true) return false;
        try
        {
            base64 = Convert.ToBase64String(PrepareImage(File.ReadAllBytes(dlg.FileName)));
            name = Path.GetFileName(dlg.FileName);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("画像を読み込めませんでした: " + ex.Message, "画像", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>Downscale big images so documents stay small (a 24mm tape is only 128 dots high).</summary>
    static byte[] PrepareImage(byte[] bytes)
    {
        var img = LabelRenderer.DecodeImage(Convert.ToBase64String(bytes));
        if (img.PixelHeight <= MaxImportHeight) return bytes;
        double s = (double)MaxImportHeight / img.PixelHeight;
        var scaled = new TransformedBitmap(img, new ScaleTransform(s, s));
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(scaled));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [RelayCommand(CanExecute = nameof(CanEditSelected))]
    void Delete()
    {
        if (Selected == null) return;
        Document.Elements.Remove(Selected);
        Selected = null;
    }

    [RelayCommand(CanExecute = nameof(CanEditSelected))]
    void Duplicate()
    {
        if (Selected == null) return;
        var copy = Selected.Clone();
        copy.X += TapeSpec.MmToRows(2);
        copy.Y += 4;
        Document.Elements.Add(copy);
        Selected = copy;
    }

    [RelayCommand(CanExecute = nameof(CanEditSelected))]
    void CenterVertically()
    {
        if (Selected == null) return;
        var b = BoundsOf(Selected);
        if (b == null) return;
        Selected.Y = (TapeDots - b.Height) / 2;
    }

    /// <summary>Sets the selected text's line height to 1/n of the printable tape width.</summary>
    [RelayCommand]
    void SetTextSize(string? lines)
    {
        if (Selected is not TextElement t || !int.TryParse(lines, out var n) || n < 1) return;
        t.SizeDots = Math.Max(6, TapeDots / n);
    }

    public void MoveSelected(int dx, int dy)
    {
        if (Selected == null) return;
        Selected.X = Math.Max(0, Selected.X + dx);
        Selected.Y += dy;
    }

    // ------------------------------------------------------------------ files

    /// <summary>Asks to save unsaved changes. Returns false if the user cancelled.</summary>
    public bool ConfirmDiscard()
    {
        if (!IsDirty) return true;
        var r = MessageBox.Show("変更を保存しますか？", "SR510 Label",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r switch
        {
            MessageBoxResult.Yes => SaveInternal(FilePath),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    [RelayCommand]
    void New()
    {
        if (!ConfirmDiscard()) return;
        var tape = Document.TapeWidthMm;
        var doc = NewDocument();
        doc.TapeWidthMm = tape;
        SetDocument(doc, null);
    }

    [RelayCommand]
    void Open()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = LabelDocument.FileFilter, Title = "ラベルを開く" };
        if (dlg.ShowDialog() == true) OpenFile(dlg.FileName);
    }

    /// <summary>Shows the given document as a new, unsaved document (used by tools/DocShots).</summary>
    public void LoadDocument(LabelDocument doc) => SetDocument(doc, null);

    public void OpenFile(string path)
    {
        try
        {
            SetDocument(LabelDocument.FromJson(File.ReadAllText(path)), path);
        }
        catch (Exception ex)
        {
            MessageBox.Show("開けませんでした: " + ex.Message, "ラベルを開く", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    void Save() => SaveInternal(FilePath);

    [RelayCommand]
    void SaveAs() => SaveInternal(null);

    bool SaveInternal(string? path)
    {
        if (path == null)
        {
            var dlg = new SaveFileDialog
            {
                Filter = LabelDocument.FileFilter,
                DefaultExt = LabelDocument.FileExtension,
                FileName = FilePath == null ? "ラベル" : Path.GetFileNameWithoutExtension(FilePath),
                Title = "名前を付けて保存",
            };
            if (dlg.ShowDialog() != true) return false;
            path = dlg.FileName;
        }
        try
        {
            TakeSnapshot();
            File.WriteAllText(path, Document.ToJson());
            FilePath = path;
            IsDirty = false;
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存できませんでした: " + ex.Message, "保存", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    // ------------------------------------------------------------------ printer

    bool CanUsePrinter() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUsePrinter))]
    async Task RefreshStatus()
    {
        IsBusy = true;
        PrinterStatus = "本体を確認しています…";
        PrinterState = "Unknown";
        try
        {
            var st = await Task.Run(() => { using var p = Sr510Printer.Open(); return p.GetStatus(); });
            ApplyStatus(st);
        }
        catch (Exception ex)
        {
            PrinterState = "Error";
            PrinterStatus = "SR510 に接続できません — " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    void ApplyStatus(Sr510Status st)
    {
        var tape = st.TapeWidthMm is { } w ? $"{w}mm テープ" : "テープなし";
        bool error = st.NoTape || st.ErrorCode != 0;
        PrinterState = error ? "Error" : "Ok";
        PrinterStatus = error ? $"SR510 — {st.ErrorText}" : $"SR510 接続中 · {tape} · {st.StateText}";
        if (st.TapeWidthMm is { } loaded && TapeWidths.Contains(loaded) && Math.Abs(loaded - Document.TapeWidthMm) > 0.01)
        {
            // follow the loaded tape; an untouched document stays "clean"
            bool wasDirty = IsDirty;
            Document.TapeWidthMm = loaded;
            if (!wasDirty && FilePath == null)
            {
                _snapshotTimer.Stop();
                _lastSnapshot = Document.ToJson();
                IsDirty = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanUsePrinter))]
    async Task Print()
    {
        var job = LabelRenderer.Render(Document);
        if (Document.Elements.Count == 0) { Progress = "印刷する内容がありません"; return; }
        if (job.Warnings.Count > 0 &&
            MessageBox.Show(string.Join("\n", job.Warnings) + "\n\nこのまま印刷しますか？", "確認",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        int copies = Math.Clamp(Copies, 1, 99);
        var options = new PrintOptions { Density = Document.Density, Cut = Document.Cut };
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            var last = await Task.Run(() =>
            {
                using var printer = Sr510Printer.Open();
                Sr510Status? st = null;
                for (int i = 1; i <= copies; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = i;
                    _ui.Invoke(() => Progress = $"印刷中… {n} / {copies}");
                    st = printer.Print(job.Bitmap, job.Tape, options, requireMatchingTape: true, ct);
                }
                return st;
            }, ct);
            Progress = $"印刷完了（{copies} 枚）";
            if (last != null) ApplyStatus(last);
        }
        catch (OperationCanceledException)
        {
            Progress = "中止しました（送信済みの1枚は印刷されることがあります）";
        }
        catch (Sr510Exception ex)
        {
            Progress = "印刷エラー: " + ex.Message;
            if (ex.Status != null) ApplyStatus(ex.Status);
            MessageBox.Show(ex.Message, "SR510 Label", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Progress = "印刷できませんでした: " + ex.Message;
            MessageBox.Show(ex.Message, "SR510 Label", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    void Cancel() => _cts?.Cancel();
}
