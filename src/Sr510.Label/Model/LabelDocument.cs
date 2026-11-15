using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Sr510.Label.Model;

public enum CodeKind { QR, Code128, Code39, JAN13 }
public enum TextAlign { Left, Center, Right }

/// <summary>
/// A label document. Element coordinates are in printer dots (180 dpi):
/// X = along the tape (feed direction), Y = across the tape (0 = top edge of the printable area).
/// </summary>
public partial class LabelDocument : ObservableObject
{
    public const string FileExtension = ".tlabel";
    public const string FileFilter = "SR510 ラベル (*.tlabel)|*.tlabel|すべてのファイル (*.*)|*.*";

    public int Version { get; set; } = 1;

    [ObservableProperty] private double _tapeWidthMm = 9;
    [ObservableProperty] private bool _fixedLength;
    [ObservableProperty] private double _lengthMm = 50;
    [ObservableProperty] private double _endMarginMm = 2;
    [ObservableProperty] private int _density;
    [ObservableProperty] private bool _cut = true;

    public ObservableCollection<LabelElement> Elements { get; set; } = new();

    // ---- persistence

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static LabelDocument FromJson(string json) =>
        JsonSerializer.Deserialize<LabelDocument>(json, Json) ?? throw new JsonException("空の文書です");
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TextElement), "text")]
[JsonDerivedType(typeof(CodeElement), "code")]
[JsonDerivedType(typeof(ImageElement), "image")]
public abstract partial class LabelElement : ObservableObject
{
    [ObservableProperty] private int _x;
    [ObservableProperty] private int _y;

    /// <summary>Everything that affects the element's pixels (not its position). Used as a render-cache key.</summary>
    public abstract string RenderKey();

    [JsonIgnore] public abstract string Kind { get; }
    /// <summary>Segoe Fluent Icons glyph for lists and headers.</summary>
    [JsonIgnore] public abstract string Glyph { get; }
    /// <summary>Short one-line description for the element list.</summary>
    [JsonIgnore] public abstract string Summary { get; }

    protected static string Shorten(string? s)
    {
        s = (s ?? "").Replace("\r", "").Replace('\n', ' ').Trim();
        return s.Length == 0 ? "（空）" : s.Length > 16 ? s[..16] + "…" : s;
    }

    public LabelElement Clone()
    {
        var json = JsonSerializer.Serialize(this, typeof(LabelElement));
        return (LabelElement)JsonSerializer.Deserialize(json, typeof(LabelElement))!;
    }
}

public partial class TextElement : LabelElement
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Summary))] private string _text = "テキスト";
    [ObservableProperty] private string _fontFamily = "BIZ UDPGothic";
    /// <summary>Height of one text line in dots (180 dpi; 7 dots ≈ 1 mm).</summary>
    [ObservableProperty] private int _sizeDots = 40;
    [ObservableProperty] private bool _bold = true;
    [ObservableProperty] private TextAlign _align = TextAlign.Left;

    public override string Kind => "文字";
    public override string Glyph => "\uE8D2";
    public override string Summary => Shorten(Text);
    public override string RenderKey() => $"T|{Text}|{FontFamily}|{SizeDots}|{Bold}|{Align}";
}

public partial class CodeElement : LabelElement
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Summary), nameof(Glyph))] private CodeKind _codeKind = CodeKind.QR;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Summary))] private string _content = "https://example.com";
    /// <summary>QR: size of one cell. Barcodes: width of the narrowest bar.</summary>
    [ObservableProperty] private int _moduleDots = 2;
    /// <summary>Bar height for 1D barcodes (QR ignores this).</summary>
    [ObservableProperty] private int _heightDots = 40;

    public override string Kind => "QR・バーコード";
    public override string Glyph => CodeKind == CodeKind.QR ? "\uED14" : "\uEE6F";
    public override string Summary => $"{CodeKind}  {Shorten(Content)}";
    public override string RenderKey() => $"C|{CodeKind}|{Content}|{ModuleDots}|{HeightDots}";
}

public partial class ImageElement : LabelElement
{
    /// <summary>Original image file bytes (PNG/JPEG/…), embedded so the document is self-contained.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Thumbnail))] private string _imageBase64 = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Summary))] private string _fileName = "";
    [ObservableProperty] private int _heightDots = 40;
    [ObservableProperty] private int _threshold = 128;
    [ObservableProperty] private bool _invert;
    /// <summary>Changes whenever the image data changes (cheap cache key instead of hashing the bytes).</summary>
    [ObservableProperty] private string _imageId = Guid.NewGuid().ToString("N");

    public override string Kind => "画像";
    public override string Glyph => "\uEB9F";
    public override string Summary => Shorten(FileName);

    System.Windows.Media.Imaging.BitmapSource? _thumb;
    string? _thumbFor;

    /// <summary>The original (grayscale/colour) image, for the property panel.</summary>
    [JsonIgnore]
    public System.Windows.Media.Imaging.BitmapSource? Thumbnail
    {
        get
        {
            if (_thumbFor == ImageBase64) return _thumb;
            _thumbFor = ImageBase64;
            try { _thumb = string.IsNullOrEmpty(ImageBase64) ? null : Rendering.LabelRenderer.DecodeImage(ImageBase64); }
            catch { _thumb = null; }
            return _thumb;
        }
    }
    public override string RenderKey() => $"I|{ImageId}|{HeightDots}|{Threshold}|{Invert}";
}
