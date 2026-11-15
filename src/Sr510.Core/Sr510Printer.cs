using System.Diagnostics;

namespace Sr510.Core;

public sealed class Sr510Exception(string message, Sr510Status? status = null) : Exception(message)
{
    public Sr510Status? Status { get; } = status;
}

/// <summary>
/// High-level print flow (see docs/PROTOCOL.md §5):
/// reset → Q(0)+status → Q(0x32)+status → data → wait state 3→0 → Q(0)+status.
/// </summary>
public sealed class Sr510Printer : IDisposable
{
    readonly Sr510Link _link;
    public Action<string>? Log { get; set; }

    public Sr510Printer(Sr510Link link) => _link = link;

    public static Sr510Printer Open() => new(Sr510Link.Open());

    public Sr510Link Link => _link;

    /// <summary>Reset handshake + Q(0). Returns the printer status.</summary>
    public Sr510Status GetStatus(TimeSpan? timeout = null)
    {
        Reset();
        return Query(0, timeout ?? TimeSpan.FromSeconds(5));
    }

    public void Reset()
    {
        if (!_link.ResetLink(TimeSpan.FromSeconds(15)))
            throw new Sr510Exception("SR510 が応答しません (準備完了になりません)。電源とUSB接続を確認してください。");
    }

    public Sr510Status Query(ushort arg, TimeSpan timeout)
    {
        _link.ClearReceive();
        _link.Write(Sr510Commands.StatusRequest(arg));
        var rec = _link.Read(Sr510Status.Length, timeout)
                  ?? throw new Sr510Exception("SR510 から状態応答がありません。");
        var st = new Sr510Status(rec);
        Log?.Invoke($"Q({arg:X2}) → {st}");
        return st;
    }

    /// <summary>Prints one label. Throws Sr510Exception on printer errors.</summary>
    public Sr510Status Print(LabelBitmap image, TapeSpec tape, PrintOptions? options = null,
        bool requireMatchingTape = true, CancellationToken ct = default)
    {
        var st = GetStatus();
        CheckError(st);
        if (requireMatchingTape && st.TapeWidthMm is { } loaded && Math.Abs(loaded - tape.WidthMm) > 0.01)
            throw new Sr510Exception($"テープ幅が違います (装着: {loaded}mm / 指定: {tape.WidthMm}mm)", st);

        st = Query(0x32, TimeSpan.FromSeconds(5));
        CheckError(st);

        var data = Sr510JobBuilder.Build(image, tape, options);
        Log?.Invoke($"印刷データ送信 {data.Length} バイト");
        _link.Write(data);

        // completion: wait for state 3 (printing) then 0 (idle); 20 s without a "printing" record = failure
        var sw = Stopwatch.StartNew();
        bool sawPrinting = false;
        Sr510Status? last = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var rec = _link.Read(Sr510Status.Length, TimeSpan.FromMilliseconds(500));
            if (rec != null)
            {
                last = new Sr510Status(rec);
                Log?.Invoke($"状態 → {last}");
                CheckError(last);
                if (last.State == 0x03) { sawPrinting = true; sw.Restart(); }
                else if (last.State == 0x00 && sawPrinting) break;
            }
            if (sw.Elapsed > TimeSpan.FromSeconds(20))
            {
                if (last?.State == 0x00) break; // finished before we saw "printing"
                throw new Sr510Exception("印刷完了の応答がありません (タイムアウト)", last);
            }
        }

        return Query(0, TimeSpan.FromSeconds(5));
    }

    static void CheckError(Sr510Status st)
    {
        if (st.NoTape || st.ErrorCode != 0) throw new Sr510Exception(st.ErrorText, st);
    }

    public void Dispose() => _link.Dispose();
}
