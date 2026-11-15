namespace Sr510.Core;

/// <summary>Tape geometry (printable dots per tape width, 180 dpi).</summary>
public sealed record TapeSpec(double WidthMm, int Dots)
{
    public const int Dpi = 180;
    public int BytesPerRow => (Dots + 7) / 8;

    public static readonly IReadOnlyList<TapeSpec> All =
    [
        new(6, 35), new(9, 53), new(12, 72), new(18, 107), new(24, 128),
    ];

    public static TapeSpec? ForWidth(double mm) => All.FirstOrDefault(t => Math.Abs(t.WidthMm - mm) < 0.01);

    public static int MmToRows(double mm) => (int)Math.Round(mm * Dpi / 25.4);
}

/// <summary>
/// A monochrome label image in "landscape" orientation: Width = length along the tape (feed direction, in rows),
/// Height = across the tape (dots). pixel[y, x] = true means black.
/// </summary>
public sealed class LabelBitmap
{
    readonly bool[,] _px;
    public int Width { get; }
    public int Height { get; }

    public LabelBitmap(int width, int height)
    {
        Width = width; Height = height;
        _px = new bool[height, width];
    }

    public bool this[int x, int y]
    {
        get => _px[y, x];
        set => _px[y, x] = value;
    }

    public void FillRect(int x, int y, int w, int h, bool black = true)
    {
        for (int yy = Math.Max(0, y); yy < Math.Min(Height, y + h); yy++)
            for (int xx = Math.Max(0, x); xx < Math.Min(Width, x + w); xx++)
                _px[yy, xx] = black;
    }
}

public sealed record PrintOptions
{
    /// <summary>Print density -3..+3 (default 0).</summary>
    public int Density { get; init; }
    /// <summary>Cut after the label (ESC f 0 + 0x0B). False = ESC f 1 and no 0x0B.</summary>
    public bool Cut { get; init; } = true;
    /// <summary>Reverse dot order within each row (mirror printing).</summary>
    public bool Mirror { get; init; }
}

/// <summary>Builds the print data stream for one label (see docs/PROTOCOL.md §4).</summary>
public static class Sr510JobBuilder
{
    const int MaxLeadFeed = 71; // leading blank feed is capped at 71 rows (~10 mm) at 180 dpi

    public static byte[] Build(LabelBitmap image, TapeSpec tape, PrintOptions? options = null)
    {
        options ??= new PrintOptions();
        if (options.Density is < -3 or > 3) throw new ArgumentOutOfRangeException(nameof(options), "Density must be -3..+3");

        var rows = RasterRows(image, tape, options.Mirror);
        var s = new List<byte>(rows.Count * (tape.BytesPerRow + 15) + 64);

        // ---- prologue
        s.AddRange([0x1B, 0x40]);                                  // ESC @
        s.AddRange([0x1B, 0x66, (byte)(options.Cut ? 0 : 1)]);     // ESC f n
        s.AddRange(Sr510Commands.Frame((byte)'D', (byte)(options.Density + 5))); // density
        s.AddRange([0x1B, 0x28, 0x47, 0x01, 0x00, 0x01]);          // ESC ( G 1 0 1

        // ---- page
        int first = rows.FindIndex(r => r != null);
        if (first < 0) first = rows.Count;           // completely blank label
        int last = rows.FindLastIndex(r => r != null);
        int lead = Math.Min(first, MaxLeadFeed);
        int pageLen = lead + (last + 1) + 1;
        if (last < 0) pageLen = lead + 1;

        AddCmd(s, 0x43, (ushort)pageLen);                           // ESC ( C : page length (rows)
        int feed = Math.Min(lead + 1, MaxLeadFeed);
        for (int i = first; i <= last; i++)
        {
            if (rows[i] == null) { feed++; continue; }
            AddCmd(s, 0x76, (ushort)feed);                          // ESC ( v : feed before this row
            AddRow(s, rows[i]!);
            feed = 1;
        }

        // ---- page end + job end
        s.Add(0x0C);
        if (options.Cut) s.Add(0x0B);
        s.AddRange([0x1B, 0x40]);
        return s.ToArray();
    }

    /// <summary>One byte[] per row along the tape; null = blank row. MSB first, 1 = black, bit 0 = bottom pixel.</summary>
    static List<byte[]?> RasterRows(LabelBitmap img, TapeSpec tape, bool mirror)
    {
        int dots = tape.Dots;
        int offsetY = (dots - img.Height) / 2; // centre the image across the tape (negative = crop)
        var rows = new List<byte[]?>(img.Width);
        for (int x = 0; x < img.Width; x++)
        {
            var row = new byte[tape.BytesPerRow];
            bool any = false;
            for (int d = 0; d < dots; d++)
            {
                // dot 0 = bottom of the landscape image
                int yInTape = dots - 1 - d;
                int y = yInTape - offsetY;
                if (y < 0 || y >= img.Height || !img[x, y]) continue;
                int bit = mirror ? dots - 1 - d : d;
                row[bit >> 3] |= (byte)(0x80 >> (bit & 7));
                any = true;
            }
            rows.Add(any ? row : null);
        }
        return rows;
    }

    static void AddCmd(List<byte> s, byte cmd, ushort value) =>
        s.AddRange([0x1B, 0x28, cmd, 0x02, 0x00, (byte)value, (byte)(value >> 8)]);

    static void AddRow(List<byte> s, byte[] row)
    {
        int n = row.Length * 8;
        s.AddRange([0x1B, 0x2E, 0x00, 0x14, 0x14, 0x01, (byte)n, (byte)(n >> 8)]); // ESC . 0 v h m nL nH
        s.AddRange(row);
    }
}
