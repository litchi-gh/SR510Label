using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sr510.Core;

public enum UsbPipeType { Control = 0, Isochronous = 1, Bulk = 2, Interrupt = 3 }

public sealed record UsbPipeInfo(UsbPipeType Type, byte PipeId, ushort MaxPacketSize, byte Interval)
{
    public bool IsIn => (PipeId & 0x80) != 0;
    public override string ToString() =>
        $"{Type,-9} {(IsIn ? "IN " : "OUT")} EP 0x{PipeId:X2}  maxPacket={MaxPacketSize}  interval={Interval}";
}

public sealed record UsbInterfaceInfo(byte Number, byte AltSetting, byte Class, byte SubClass, byte Protocol, byte NumEndpoints);

/// <summary>Thin WinUSB wrapper (device must have WinUSB bound, e.g. via Zadig).</summary>
public sealed class WinUsbDevice : IDisposable
{
    static readonly Guid GuidDevInterfaceUsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    readonly SafeFileHandle _file;
    IntPtr _usb;

    public string Path { get; }
    public UsbInterfaceInfo Interface { get; }
    public IReadOnlyList<UsbPipeInfo> Pipes { get; }

    WinUsbDevice(string path, SafeFileHandle file, IntPtr usb)
    {
        Path = path;
        _file = file;
        _usb = usb;

        if (!WinUsb_QueryInterfaceSettings(_usb, 0, out var id))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_QueryInterfaceSettings failed");
        Interface = new UsbInterfaceInfo(id.bInterfaceNumber, id.bAlternateSetting, id.bInterfaceClass,
            id.bInterfaceSubClass, id.bInterfaceProtocol, id.bNumEndpoints);

        var pipes = new List<UsbPipeInfo>();
        for (byte i = 0; i < id.bNumEndpoints; i++)
        {
            if (!WinUsb_QueryPipe(_usb, 0, i, out var p))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"WinUsb_QueryPipe({i}) failed");
            pipes.Add(new UsbPipeInfo((UsbPipeType)p.PipeType, p.PipeId, p.MaximumPacketSize, p.Interval));
        }
        Pipes = pipes;
    }

    /// <summary>Device interface paths for the given VID/PID (Zadig/WinUSB GUIDs first, then the generic USB device GUID).</summary>
    public static IReadOnlyList<string> FindDevicePaths(ushort vid, ushort pid)
    {
        var guids = new List<Guid>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vid:X4}&PID_{pid:X4}");
            if (key != null)
                foreach (var inst in key.GetSubKeyNames())
                {
                    using var dp = key.OpenSubKey($@"{inst}\Device Parameters");
                    if (dp?.GetValue("DeviceInterfaceGUIDs") is string[] multi)
                        foreach (var g in multi) if (Guid.TryParse(g, out var gg)) guids.Add(gg);
                    if (dp?.GetValue("DeviceInterfaceGUID") is string single && Guid.TryParse(single, out var sg))
                        guids.Add(sg);
                }
        }
        catch { /* registry access is best effort */ }
        guids.Add(GuidDevInterfaceUsbDevice);

        var match = $"vid_{vid:x4}&pid_{pid:x4}";
        var result = new List<string>();
        foreach (var g in guids.Distinct())
            foreach (var p in GetInterfacePaths(g))
                if (p.Contains(match, StringComparison.OrdinalIgnoreCase) &&
                    !result.Contains(p, StringComparer.OrdinalIgnoreCase))
                    result.Add(p);
        return result;
    }

    public static WinUsbDevice Open(string path)
    {
        var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero,
            OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateFile failed: {path}");
        if (!WinUsb_Initialize(h, out var usb))
        {
            var err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new Win32Exception(err, "WinUsb_Initialize failed (is WinUSB bound to the device?)");
        }
        return new WinUsbDevice(path, h, usb);
    }

    public void SetPipeTimeout(byte pipeId, uint milliseconds)
    {
        if (!WinUsb_SetPipePolicy(_usb, pipeId, PIPE_TRANSFER_TIMEOUT, 4, ref milliseconds))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"SetPipePolicy(0x{pipeId:X2}) failed");
    }

    /// <summary>Reads from a pipe. Returns bytes read, or -1 on timeout.</summary>
    public int Read(byte pipeId, byte[] buffer, int count)
    {
        if (WinUsb_ReadPipe(_usb, pipeId, buffer, (uint)count, out var n, IntPtr.Zero)) return (int)n;
        var err = Marshal.GetLastWin32Error();
        if (err == ERROR_SEM_TIMEOUT) return -1;
        throw new Win32Exception(err, $"ReadPipe(0x{pipeId:X2}) failed");
    }

    /// <summary>Writes to a pipe. Returns bytes written, or -1 on timeout.</summary>
    public int Write(byte pipeId, byte[] buffer, int count)
    {
        if (WinUsb_WritePipe(_usb, pipeId, buffer, (uint)count, out var n, IntPtr.Zero)) return (int)n;
        var err = Marshal.GetLastWin32Error();
        if (err == ERROR_SEM_TIMEOUT) return -1;
        throw new Win32Exception(err, $"WritePipe(0x{pipeId:X2}) failed");
    }

    public int ControlTransfer(byte requestType, byte request, ushort value, ushort index, byte[]? data, ushort length)
    {
        var setup = new WINUSB_SETUP_PACKET
        { RequestType = requestType, Request = request, Value = value, Index = index, Length = length };
        if (!WinUsb_ControlTransfer(_usb, setup, data, length, out var n, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                $"ControlTransfer({requestType:X2} {request:X2}) failed");
        return (int)n;
    }

    public void ResetPipe(byte pipeId) => WinUsb_ResetPipe(_usb, pipeId);
    public void AbortPipe(byte pipeId) => WinUsb_AbortPipe(_usb, pipeId);

    public void Dispose()
    {
        if (_usb != IntPtr.Zero) { WinUsb_Free(_usb); _usb = IntPtr.Zero; }
        _file.Dispose();
    }

    static List<string> GetInterfacePaths(Guid guid)
    {
        var list = new List<string>();
        if (CM_Get_Device_Interface_List_SizeW(out var len, ref guid, null, 0) != 0 || len <= 1) return list;
        var buf = new char[len];
        if (CM_Get_Device_Interface_ListW(ref guid, null, buf, len, 0) != 0) return list;
        foreach (var s in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries)) list.Add(s);
        return list;
    }

    // ---- P/Invoke ----
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_FLAG_OVERLAPPED = 0x40000000;
    const uint PIPE_TRANSFER_TIMEOUT = 0x03;
    const int ERROR_SEM_TIMEOUT = 121;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct USB_INTERFACE_DESCRIPTOR
    {
        public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints,
            bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINUSB_PIPE_INFORMATION
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WINUSB_SETUP_PACKET
    {
        public byte RequestType, Request;
        public ushort Value, Index, Length;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid guid, string? deviceId, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? deviceId, [Out] char[] buffer, int len, int flags);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr iface);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_Free(IntPtr iface);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_QueryInterfaceSettings(IntPtr iface, byte altIndex, out USB_INTERFACE_DESCRIPTOR desc);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_QueryPipe(IntPtr iface, byte altIndex, byte pipeIndex, out WINUSB_PIPE_INFORMATION info);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_SetPipePolicy(IntPtr iface, byte pipeId, uint policy, uint len, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_ReadPipe(IntPtr iface, byte pipeId, [Out] byte[] buf, uint len, out uint transferred, IntPtr ov);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_WritePipe(IntPtr iface, byte pipeId, byte[] buf, uint len, out uint transferred, IntPtr ov);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_ControlTransfer(IntPtr iface, WINUSB_SETUP_PACKET setup, byte[]? buf, uint len, out uint transferred, IntPtr ov);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_ResetPipe(IntPtr iface, byte pipeId);

    [DllImport("winusb.dll", SetLastError = true)]
    static extern bool WinUsb_AbortPipe(IntPtr iface, byte pipeId);
}
