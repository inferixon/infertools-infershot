using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace Infershot;

internal sealed class TrayIcon : IDisposable
{
    private const int Notification = 0x8001;
    private const uint UseGuid = 0x20;
    private const string WindowName = "InferShot Tray";
    private const string SettingsMessage = "InferShot.OpenSettings.d550da51";
    private readonly Drawing.Icon icon;
    private readonly HwndSource window;
    private readonly Action settings;
    private readonly Action help;
    private readonly Action exit;
    private readonly Action<string> trace;
    private readonly uint taskbarCreated;
    private readonly uint settingsRequested;
    private NotificationData data;
    private bool menuOpen;

    public TrayIcon(Action openSettings, Action openHelp, Action exit, Action<string> trace)
    {
        settings = openSettings;
        help = openHelp;
        this.exit = exit;
        this.trace = trace;
        icon = CreateIcon();
        window = new HwndSource(new HwndSourceParameters(WindowName) { WindowStyle = 0, Width = 0, Height = 0 });
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        settingsRequested = RegisterWindowMessage(SettingsMessage);
        window.AddHook(Receive);
        data = new NotificationData
        {
            Size = (uint)Marshal.SizeOf<NotificationData>(), Window = window.Handle, Id = 1,
            Flags = 0x87 | UseGuid, Callback = Notification, Icon = icon.Handle, Tip = "InferShot",
            Info = "", InfoTitle = "", Version = 4,
            Guid = new Guid("d550da51-2ef3-4268-b668-1bd28f802bb5")
        };
        if (!Add()) trace("notification icon unavailable");
    }

    private bool Add()
    {
        if (!Notify(0, ref data))
        {
            // Explorer associates a GUID with the executable path. A moved or test copy can already own it.
            if ((data.Flags & UseGuid) == 0) return false;
            var fallback = data;
            fallback.Flags &= ~UseGuid;
            if (!Notify(0, ref fallback)) return false;
            data = fallback;
        }
        Notify(4, ref data);
        return true;
    }

    public static void RequestSettings()
    {
        var hwnd = FindWindow(null, WindowName);
        var message = RegisterWindowMessage(SettingsMessage);
        if (hwnd != 0 && message != 0) PostMessage(hwnd, message, 0, 0);
    }

    public static void RequestExit(int processId)
    {
        nint hwnd = 0;
        while ((hwnd = FindWindowEx(0, hwnd, null, WindowName)) != 0)
            if (Native.GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == processId)
                Native.PostMessage(hwnd, 0x0010, 0, 0);
    }

    private nint Receive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == taskbarCreated) Add();
        if (settingsRequested != 0 && message == settingsRequested)
        {
            handled = true;
            window.Dispatcher.BeginInvoke(settings);
            return 0;
        }
        if (message == 0x0010)
        {
            handled = true;
            window.Dispatcher.BeginInvoke(exit);
            return 0;
        }
        if (message != Notification) return 0;
        handled = true;
        switch ((int)lParam & 0xffff)
        {
            case 0x007B when !menuOpen:
            case 0x0205 when !menuOpen:
                menuOpen = true;
                trace("tray menu requested");
                window.Dispatcher.BeginInvoke(DispatcherPriority.Input, ShowMenu);
                break;
            case 0x0400: // NIN_SELECT.
            case 0x0401: // NIN_KEYSELECT.
            case 0x0203: // WM_LBUTTONDBLCLK.
                window.Dispatcher.BeginInvoke(settings);
                break;
        }
        return 0;
    }

    private void ShowMenu()
    {
        uint command = 0;
        nint menu = 0;
        try
        {
            if (!Native.GetCursorPos(out var cursor)) return;
            menu = CreatePopupMenu();
            if (menu == 0) return;
            AppendMenu(menu, 0, 1, "Settings");
            AppendMenu(menu, 0, 3, "Help");
            AppendMenu(menu, 0, 2, "Exit");
            Native.FocusWindow(window.Handle);
            command = TrackPopupMenuEx(menu, 0x0182, cursor.X, cursor.Y, window.Handle, 0);
            PostMessage(window.Handle, 0, 0, 0);
        }
        finally
        {
            menuOpen = false;
            if (menu != 0) DestroyMenu(menu);
        }
        trace($"tray menu command {command}");
        if (command == 1) settings();
        else if (command == 2) exit();
        else if (command == 3) help();
        else Notify(3, ref data);
    }

    private static Drawing.Icon CreateIcon()
    {
        using var stream = WindowBrand.OpenIcon();
        var size = System.Windows.Forms.SystemInformation.SmallIconSize;
        return new Drawing.Icon(stream, size.Width, size.Height);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotificationData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Notify(uint message, ref NotificationData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string title);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint options);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? className, string windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string windowName);

    public void Dispose()
    {
        Notify(2, ref data);
        window.Dispose();
        icon.Dispose();
    }
}
