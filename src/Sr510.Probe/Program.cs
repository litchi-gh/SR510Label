using System.Text;
using Sr510.Core;

Console.OutputEncoding = Encoding.UTF8;
var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";

try
{
    switch (cmd)
    {
        case "find": Find(); break;
        case "info": Info(); break;
        case "listen": Listen(args.Length > 1 ? int.Parse(args[1]) : 10); break;
        case "status": Status(args.Length > 1 ? Convert.ToUInt16(args[1], 16) : (ushort)0); break;
        case "raw": Raw(string.Join("", args.Skip(1))); break;
        case "dump": DumpJob(double.Parse(args.ElementAtOrDefault(1) ?? "12"), args.ElementAtOrDefault(2) ?? "job.bin"); break;
        case "testprint": TestPrint(double.Parse(args.ElementAtOrDefault(1) ?? "12")); break;
        default:
            Console.WriteLine("""
                SR510 probe (印刷はしません)
                  find            : SR510 のデバイスパスを探す
                  info            : インターフェース / エンドポイント一覧
                  listen [秒]     : 割り込みパケットを表示 (既定 10 秒)
                  status [hex]    : リセット → 状態要求 Q(arg) → 64バイト応答を表示 (既定 arg=0)
                  raw <hex>       : 任意のバイト列を送信して応答を表示 (上級者向け)
                  dump [幅mm] [file] : テスト印刷データをファイルに書き出す (本体不要)
                  testprint [幅mm]   : 向き確認用のテストパターンを1枚印刷 (既定 12mm)
                """);
            break;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"エラー: {ex.Message}");
    return 1;
}

static void Find()
{
    var paths = WinUsbDevice.FindDevicePaths(Sr510Link.Vid, Sr510Link.Pid);
    if (paths.Count == 0) Console.WriteLine("見つかりません (WinUSB 未割り当ての可能性)");
    foreach (var p in paths) Console.WriteLine(p);
}

static void Info()
{
    foreach (var p in WinUsbDevice.FindDevicePaths(Sr510Link.Vid, Sr510Link.Pid))
    {
        Console.WriteLine(p);
        using var d = WinUsbDevice.Open(p);
        var i = d.Interface;
        Console.WriteLine($"  Interface {i.Number} alt {i.AltSetting} class {i.Class:X2}/{i.SubClass:X2}/{i.Protocol:X2}, endpoints={i.NumEndpoints}");
        foreach (var pipe in d.Pipes) Console.WriteLine("  " + pipe);
        return;
    }
    Console.WriteLine("見つかりません");
}

static Sr510Link OpenLink(bool verbose)
{
    var link = Sr510Link.Open();
    Console.WriteLine("接続: " + link.Device.Path);
    foreach (var p in link.Device.Pipes) Console.WriteLine("  " + p);
    if (verbose)
    {
        AttachIntLogger(link);
        link.BulkInData += b => Console.WriteLine($"  [BULK] {b.Length} bytes");
    }
    return link;
}

static void Listen(int seconds)
{
    using var link = OpenLink(verbose: true);
    Console.WriteLine($"{seconds} 秒間、割り込みパケットを待ちます…");
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    if (!link.ReceivedAnyStatusPacket) Console.WriteLine("  (パケットなし)");
    if (link.ReaderError != null) Console.WriteLine("  受信エラー: " + link.ReaderError.Message);
}

static void Status(ushort arg)
{
    using var link = OpenLink(verbose: true);
    Console.WriteLine("リセット (vendor 0x00) → 準備完了待ち…");
    var ok = link.ResetLink(TimeSpan.FromSeconds(15));
    Console.WriteLine(ok ? "  準備完了" : "  準備完了になりませんでした (続行します)");

    var q = Sr510Commands.StatusRequest(arg);
    Console.WriteLine($"状態要求送信: {Hex(q)}");
    link.Write(q);

    var rec = link.Read(Sr510Status.Length, TimeSpan.FromSeconds(5));
    if (rec == null)
    {
        var partial = link.ReadAll();
        Console.WriteLine($"64バイトの応答がありませんでした (受信 {partial.Length} バイト)");
        if (partial.Length > 0) Dump(partial);
        if (link.ReaderError != null) Console.WriteLine("受信エラー: " + link.ReaderError.Message);
        return;
    }
    Console.WriteLine("応答 64 バイト:");
    Dump(rec);
    Console.WriteLine();
    Console.WriteLine(new Sr510Status(rec));
    Thread.Sleep(300);
    var extra = link.ReadAll();
    if (extra.Length > 0) { Console.WriteLine($"追加で {extra.Length} バイト受信:"); Dump(extra); }
}

static void Raw(string hex)
{
    var data = Convert.FromHexString(hex.Replace(" ", ""));
    using var link = OpenLink(verbose: true);
    link.ResetLink(TimeSpan.FromSeconds(15));
    Console.WriteLine($"送信: {Hex(data)}");
    link.Write(data);
    Thread.Sleep(2000);
    var r = link.ReadAll();
    Console.WriteLine($"受信 {r.Length} バイト");
    if (r.Length > 0) Dump(r);
}

// Orientation test: 30 mm long frame, a solid block at the image's top-left, a thin bar along the bottom edge.
static LabelBitmap TestPattern(TapeSpec tape)
{
    int w = TapeSpec.MmToRows(30), h = tape.Dots;
    var img = new LabelBitmap(w, h);
    img.FillRect(0, 0, w, 2); img.FillRect(0, h - 2, w, 2);       // top / bottom border
    img.FillRect(0, 0, 2, h); img.FillRect(w - 2, 0, 2, h);       // left / right border
    img.FillRect(4, 4, h / 2, h / 2);                              // block at top-left
    img.FillRect(w / 2, h - 6, w / 2 - 4, 2);                      // bar at bottom-right
    return img;
}

static void DumpJob(double mm, string file)
{
    var tape = TapeSpec.ForWidth(mm) ?? throw new ArgumentException($"未対応のテープ幅: {mm}mm");
    var data = Sr510JobBuilder.Build(TestPattern(tape), tape);
    File.WriteAllBytes(file, data);
    Console.WriteLine($"{file}: {data.Length} バイト ({tape.WidthMm}mm, {tape.Dots} dots)");
    Dump(data.Take(96).ToArray());
    Console.WriteLine("  …");
    Dump(data.Skip(data.Length - 16).ToArray());
}

static void TestPrint(double mm)
{
    var tape = TapeSpec.ForWidth(mm) ?? throw new ArgumentException($"未対応のテープ幅: {mm}mm");
    using var printer = Sr510Printer.Open();
    printer.Log = s => Console.WriteLine("  " + s);
    AttachIntLogger(printer.Link);
    Console.WriteLine($"テスト印刷: {tape.WidthMm}mm テープ, 長さ30mm");
    var st = printer.Print(TestPattern(tape), tape);
    Console.WriteLine("完了: " + st);
}

// Interrupt packets arrive every ~5 ms; print only when the content changes.
static void AttachIntLogger(Sr510Link link)
{
    string? prev = null; int repeats = 0;
    link.InterruptPacket += b =>
    {
        var h = Hex(b);
        if (h == prev) { repeats++; return; }
        Console.WriteLine($"  [INT ] {h}" + (prev != null ? $"   (前の値 x{repeats + 1})" : ""));
        prev = h; repeats = 0;
    };
}

static string Hex(byte[] b) => string.Join(" ", b.Select(x => x.ToString("X2")));

static void Dump(byte[] b)
{
    for (int i = 0; i < b.Length; i += 16)
    {
        var row = b.Skip(i).Take(16).ToArray();
        var ascii = new string(row.Select(x => x is >= 0x20 and < 0x7F ? (char)x : '.').ToArray());
        Console.WriteLine($"  {i:X4}: {Hex(row),-47}  {ascii}");
    }
}
