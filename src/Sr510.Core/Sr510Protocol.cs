using System.Text;

namespace Sr510.Core;

/// <summary>ESC { len cmd data… sum } framing used by the SR510 (Epson ESC/P-L2 style).</summary>
public static class Sr510Commands
{
    /// <summary>len = cmd + data + checksum + '}' ; checksum = (cmd + Σdata) &amp; 0xFF.</summary>
    public static byte[] Frame(byte cmd, params byte[] data)
    {
        var f = new byte[data.Length + 6];
        f[0] = 0x1B; f[1] = 0x7B; f[2] = (byte)(data.Length + 3); f[3] = cmd;
        int sum = cmd;
        for (int i = 0; i < data.Length; i++) { f[4 + i] = data[i]; sum += data[i]; }
        f[4 + data.Length] = (byte)sum;
        f[5 + data.Length] = 0x7D;
        return f;
    }

    /// <summary>Status request "Q": 0 = plain status, 0x32 = before print data (status is then pushed automatically), 10 = before feed.</summary>
    public static byte[] StatusRequest(ushort arg = 0) => Frame((byte)'Q', (byte)arg, (byte)(arg >> 8));
}

/// <summary>64-byte status record (Epson-style ASCII text, see docs/PROTOCOL.md §3).</summary>
public sealed class Sr510Status
{
    public const int Length = 64;
    public byte[] Raw { get; }

    public Sr510Status(byte[] raw)
    {
        if (raw.Length < Length) throw new ArgumentException("status record must be 64 bytes");
        Raw = raw;
    }

    // Two ASCII digits decoded as (d0-'0')*16 + (d1-'0'), i.e. "21" -> 0x21.
    static int Bcd(byte a, byte b) => ((a - '0') << 4) + (b - '0');
    static int Hex(byte a, byte b) =>
        int.TryParse(Encoding.ASCII.GetString([a, b]), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : -1;

    public int State => Bcd(Raw[0x0C], Raw[0x0D]) & 0xFF;
    public int ErrorCode => Bcd(Raw[0x12], Raw[0x13]) & 0xFF;
    public int TapeCode => Hex(Raw[0x24], Raw[0x25]);

    public bool NoTape => TapeCode is 0x00 or 0xFF or -1;

    public string StateText => State switch
    {
        0x00 => "待機中",
        0x03 => "印刷中",
        _ => $"不明な状態 (0x{State:X2})",
    };

    public double? TapeWidthMm => TapeCode switch
    {
        0x01 => 6, 0x02 => 9, 0x03 => 12, 0x04 => 18, 0x05 => 24, 0x06 => 36,
        0x0B => 4, 0x11 => 24, 0x12 => 36,
        _ => null,
    };

    public string ErrorText => (NoTape ? 0x06 : ErrorCode) switch
    {
        0x00 => "エラーなし",
        0x01 => "カッターエラー",
        0x06 => "テープカートリッジがありません",
        0x15 => "ヘッドが高温です",
        0x20 => "本体で印刷が中止されました",
        0x21 => "カバーが開いています",
        0x22 => "電圧が低下しています",
        0x23 => "電源が切られました",
        0x30 => "モーターエラー",
        var c => $"本体エラー (0x{c:X2})",
    };

    /// <summary>All "KEY:VALUE;" fields of the Epson-style text record (e.g. ST, ER, WR, RV, TW, TR, CT, OP).</summary>
    public IReadOnlyDictionary<string, string> Fields
    {
        get
        {
            var d = new Dictionary<string, string>();
            var text = Encoding.ASCII.GetString(Raw).Split('\x0C')[0];
            var nl = text.IndexOf('\n');
            foreach (var part in text[(nl + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split(':', 2);
                if (kv.Length == 2) d[kv[0].Trim()] = kv[1].Trim();
            }
            return d;
        }
    }

    public string FieldsText => string.Join(" ", Fields.Select(kv => $"{kv.Key}:{kv.Value}"));

    public override string ToString() =>
        $"状態={StateText}  エラー={ErrorText}  テープ={(TapeWidthMm is { } w ? $"{w}mm" : $"不明(code 0x{TapeCode:X2})")}";
}
