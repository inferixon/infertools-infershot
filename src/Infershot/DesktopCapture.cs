using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed record DesktopCapture(Int32Rect Bounds, BitmapSource Image)
{
    public static DesktopCapture Grab(Int32Rect? region = null)
    {
        var bounds = region ?? new Int32Rect(Native.VirtualMetric(76), Native.VirtualMetric(77),
            Native.VirtualMetric(78), Native.VirtualMetric(79));
        var stride = checked(bounds.Width * 4);
        var length = checked(stride * bounds.Height);
        var screen = Native.GetDC(0);
        if (screen == 0) throw new Win32Exception();
        nint memory = 0, bitmap = 0, previous = 0;
        try
        {
            memory = Native.CreateCompatibleDC(screen);
            if (memory == 0) throw new Win32Exception();
            var header = new Native.BitmapHeader
            {
                Size = 40, Width = bounds.Width, Height = -bounds.Height, Planes = 1, Bits = 32
            };
            bitmap = Native.CreateDIBSection(screen, in header, 0, out var pixels, 0, 0);
            if (bitmap == 0) throw new Win32Exception();
            previous = Native.SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1) throw new Win32Exception();
            if (!Native.BitBlt(memory, 0, 0, bounds.Width, bounds.Height,
                screen, bounds.X, bounds.Y, 0x40CC0020))
                throw new Win32Exception();
            Native.GdiFlush();

            // One copy into WPF storage. Bgr32 ignores the undefined GDI alpha byte.
            var image = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96,
                PixelFormats.Bgr32, null, pixels, length, stride);
            image.Freeze();
            return new DesktopCapture(bounds, image);
        }
        finally
        {
            if (previous != 0 && previous != -1) Native.SelectObject(memory, previous);
            if (bitmap != 0) Native.DeleteObject(bitmap);
            if (memory != 0) Native.DeleteDC(memory);
            Native.ReleaseDC(0, screen);
        }
    }
}

internal static class Native
{
    internal delegate nint HookProc(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ScreenPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ScreenRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public ScreenRect Monitor, Work; public uint Flags; }

    internal static Int32Rect WorkAreaAtCursor() => CursorMonitorBounds(workArea: true);
    internal static Int32Rect MonitorAtCursor() => CursorMonitorBounds(workArea: false);
    internal static Int32Rect MonitorAtPoint(int x, int y) => MonitorBounds(new ScreenPoint { X = x, Y = y }, workArea: false);

    private static Int32Rect CursorMonitorBounds(bool workArea) =>
        GetCursorPos(out var point) ? MonitorBounds(point, workArea) : PrimaryMonitorBounds();

    private static Int32Rect MonitorBounds(ScreenPoint point, bool workArea)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfo(MonitorFromPoint(point, 2), ref info))
        {
            var rect = workArea ? info.Work : info.Monitor;
            return new Int32Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
        return PrimaryMonitorBounds();
    }

    private static Int32Rect PrimaryMonitorBounds() => new(0, 0, VirtualMetric(0), VirtualMetric(1));

    internal static void FocusWindow(nint hwnd)
    {
        if (GetForegroundWindow() == hwnd || SetForegroundWindow(hwnd)) return;
        var caller = GetCurrentThreadId();
        var other = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        if (other == 0 || other == caller || !AttachThreadInput(caller, other, true)) return;
        try { SetForegroundWindow(hwnd); }
        finally { AttachThreadInput(caller, other, false); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
    internal static extern int VirtualMetric(int metric);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint window, out ScreenRect rect);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(ScreenPoint point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")]
    internal static extern int DwmFlush();
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint GetDC(nint window);
    [DllImport("user32.dll")]
    internal static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateDIBSection(nint dc, in BitmapHeader header, uint usage,
        out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")]
    internal static extern int DeleteObject(nint item);
    [DllImport("gdi32.dll")]
    internal static extern int DeleteDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BitBlt(nint target, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint rasterOperation);
    [DllImport("gdi32.dll")]
    internal static extern int GdiFlush();
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, nint processId);
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AttachThreadInput(uint caller, uint other, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint window);
    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    internal static extern nint SetWindowsHookEx(int kind, HookProc callback, nint module, uint threadId);
    [DllImport("user32.dll")]
    internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")]
    internal static extern int UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    internal static extern nint GetModuleHandle(nint name);
}
