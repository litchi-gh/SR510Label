using System.Diagnostics;

namespace Sr510.Core;

/// <summary>
/// SR510 link layer over WinUSB (see docs/PROTOCOL.md §1):
///  - Interrupt IN: 4-byte packets. byte0 bit0 = ready, bytes2-3 (LE) = bytes waiting on bulk IN
///    (0xFFFF = keep reading the previously announced amount).
///  - Write: vendor request 0x40/0x01 with the length (LE u16) as data, then one bulk OUT transfer.
///  - Reset: vendor request 0x40/0x00, then wait until ready.
///  - Partial-write query after timeout: vendor request 0xC0/0x02 (2 bytes).
/// </summary>
public sealed class Sr510Link : IDisposable
{
    public const ushort Vid = 0x0D8A, Pid = 0x0101;
    const int MaxChunk = 4096;          // send in chunks of at most 4096 bytes
    const uint WriteTimeoutMs = 5000;   // fixed 5 s timeout per bulk OUT

    readonly WinUsbDevice _dev;
    readonly byte _bulkOut, _bulkIn, _intIn;
    readonly int _intMax;
    readonly Thread _reader;
    readonly object _rxLock = new();
    readonly List<byte> _rx = new();
    volatile bool _stop;
    volatile bool _ready = true;        // assume "ready" until the first status packet arrives
    volatile bool _gotPacket;

    public WinUsbDevice Device => _dev;
    public bool Ready => _ready;
    public bool ReceivedAnyStatusPacket => _gotPacket;
    public Exception? ReaderError { get; private set; }

    /// <summary>Raised on the reader thread for every interrupt packet (diagnostics).</summary>
    public event Action<byte[]>? InterruptPacket;
    /// <summary>Raised on the reader thread for every bulk IN chunk (diagnostics).</summary>
    public event Action<byte[]>? BulkInData;

    Sr510Link(WinUsbDevice dev)
    {
        _dev = dev;
        var bo = dev.Pipes.FirstOrDefault(p => p.Type == UsbPipeType.Bulk && !p.IsIn);
        var bi = dev.Pipes.FirstOrDefault(p => p.Type == UsbPipeType.Bulk && p.IsIn);
        var ii = dev.Pipes.FirstOrDefault(p => p.Type == UsbPipeType.Interrupt && p.IsIn);
        if (bo == null || bi == null || ii == null)
            throw new InvalidOperationException(
                "Unexpected endpoint layout: " + string.Join("; ", dev.Pipes.Select(p => p.ToString())));
        _bulkOut = bo.PipeId; _bulkIn = bi.PipeId; _intIn = ii.PipeId;
        _intMax = Math.Max((int)ii.MaxPacketSize, 4);

        dev.SetPipeTimeout(_bulkOut, WriteTimeoutMs);
        dev.SetPipeTimeout(_intIn, 500);
        dev.SetPipeTimeout(_bulkIn, 2000);

        _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "SR510 reader" };
        _reader.Start();
    }

    public static Sr510Link Open()
    {
        var paths = WinUsbDevice.FindDevicePaths(Vid, Pid);
        if (paths.Count == 0)
            throw new InvalidOperationException(
                "SR510 (VID_0D8A&PID_0101) was not found as a WinUSB device. Bind WinUSB with Zadig first.");
        Exception? last = null;
        foreach (var p in paths)
        {
            try { return new Sr510Link(WinUsbDevice.Open(p)); }
            catch (Exception ex) { last = ex; }
        }
        throw new InvalidOperationException("Could not open SR510: " + last?.Message, last);
    }

    void ReaderLoop()
    {
        var ibuf = new byte[_intMax];
        var bbuf = new byte[MaxChunk];
        int pending = 0;
        try
        {
            while (!_stop)
            {
                int n = _dev.Read(_intIn, ibuf, ibuf.Length);
                if (n <= 0) continue;                       // timeout or empty
                var pkt = ibuf.AsSpan(0, n).ToArray();
                _gotPacket = true;
                _ready = (pkt[0] & 0x01) != 0;
                InterruptPacket?.Invoke(pkt);
                if (n >= 4)
                {
                    int count = pkt[2] | (pkt[3] << 8);
                    if (count != 0xFFFF) pending = count;
                }
                while (pending > 0 && !_stop)
                {
                    int want = Math.Min(pending, bbuf.Length);
                    int got = _dev.Read(_bulkIn, bbuf, want);
                    if (got <= 0) break;                    // timeout: wait for the next announcement
                    var chunk = bbuf.AsSpan(0, got).ToArray();
                    lock (_rxLock) { _rx.AddRange(chunk); Monitor.PulseAll(_rxLock); }
                    BulkInData?.Invoke(chunk);
                    pending -= got;
                }
            }
        }
        catch (Exception ex) when (_stop) { _ = ex; }
        catch (Exception ex) { ReaderError = ex; }
    }

    /// <summary>Link reset: vendor request 0, wait for ready, clear receive buffer.</summary>
    public bool ResetLink(TimeSpan timeout)
    {
        _dev.ControlTransfer(0x40, 0x00, 0, 0, null, 0);
        var sw = Stopwatch.StartNew();
        // give the device a moment to drop "ready" and report again
        Thread.Sleep(100);
        while (!_ready && sw.Elapsed < timeout) Thread.Sleep(50);
        ClearReceive();
        return _ready;
    }

    public void ClearReceive()
    {
        lock (_rxLock) _rx.Clear();
    }

    public int Available { get { lock (_rxLock) return _rx.Count; } }

    /// <summary>Waits until <paramref name="count"/> bytes have been received. Returns null on timeout.</summary>
    public byte[]? Read(int count, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        lock (_rxLock)
        {
            while (_rx.Count < count)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || ReaderError != null) return null;
                Monitor.Wait(_rxLock, left);
            }
            var r = _rx.GetRange(0, count).ToArray();
            _rx.RemoveRange(0, count);
            return r;
        }
    }

    /// <summary>Returns everything received so far.</summary>
    public byte[] ReadAll()
    {
        lock (_rxLock) { var r = _rx.ToArray(); _rx.Clear(); return r; }
    }

    /// <summary>Sends data in ≤4096-byte chunks (vendor length announcement + bulk OUT per chunk).</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        var buf = new byte[MaxChunk];
        int offset = 0;
        while (offset < data.Length)
        {
            int len = Math.Min(MaxChunk, data.Length - offset);
            data.Slice(offset, len).CopyTo(buf);
            var lenBytes = new[] { (byte)len, (byte)(len >> 8) };
            _dev.ControlTransfer(0x40, 0x01, 0, 0, lenBytes, 2);
            int n = _dev.Write(_bulkOut, buf, len);
            if (n < 0)
            {
                _dev.ResetPipe(_bulkOut);
                var acc = new byte[2];
                _dev.ControlTransfer(0xC0, 0x02, 0, 0, acc, 2);
                int accepted = acc[0] | (acc[1] << 8);
                throw new TimeoutException(
                    $"Bulk write timed out after {offset} bytes + {accepted} of {len} in the current chunk.");
            }
            offset += n;
        }
    }

    public void Dispose()
    {
        _stop = true;
        try { _dev.AbortPipe(_intIn); _dev.AbortPipe(_bulkIn); } catch { }
        _reader.Join(2000);
        _dev.Dispose();
    }
}
