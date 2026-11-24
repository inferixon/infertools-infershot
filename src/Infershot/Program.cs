using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Infershot;

internal sealed class Program : Application
{
    private readonly Native.HookProc hookCallback;
    private nint hook;
    private bool swallowing;
    private bool opening;
    private SelectionWindow? overlay;
    private string configPath = CaptureSettings.DefaultPath;
    private string? tracePath;
    private ModifierKeys captureModifiers;

    private Program()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        hookCallback = OnKeyboard;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Program();
        try
        {
            app.Configure(args);
            using var instance = new Mutex(true, @"Local\InferShot.Wpf", out var first);
            if (!first) return;
            app.Run();
        }
        catch (Exception error)
        {
            app.Trace(error.ToString());
            MessageBox.Show(error.Message, "InferShot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Configure(string[] args)
    {
        Shortcut? shortcut = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (i + 1 == args.Length) throw new ArgumentException($"Missing value for {args[i]}.");
            switch (args[i])
            {
                case "--config": configPath = Path.GetFullPath(args[++i]); break;
                case "--hotkey": shortcut = Shortcut.Parse(args[++i]); break;
                case "--trace": tracePath = Path.GetFullPath(args[++i]); break;
                default: throw new ArgumentException($"Unknown argument {args[i]}.");
            }
        }
        var capture = shortcut ?? CaptureSettings.Load(configPath).Capture;
        if (capture.Key != Key.PrintScreen)
            throw new ArgumentException("The capture shortcut must use PrintScreen.");
        captureModifiers = capture.Modifiers;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        hook = Native.SetWindowsHookEx(13, hookCallback, Native.GetModuleHandle(0), 0);
        if (hook == 0) throw new Win32Exception();
        Trace("ready");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (hook != 0) Native.UnhookWindowsHookEx(hook);
        base.OnExit(e);
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code < 0 || Marshal.ReadInt32(data) != 0x2C)
            return Native.CallNextHookEx(hook, code, message, data);

        if ((int)message is 0x101 or 0x105)
        {
            if (!swallowing) return Native.CallNextHookEx(hook, code, message, data);
            swallowing = false;
            return 1;
        }
        if ((int)message is 0x100 or 0x104)
        {
            if (swallowing) return 1;
            if (CurrentModifiers() == captureModifiers)
            {
                swallowing = true;
                if (!opening && overlay is null)
                {
                    opening = true;
                    var started = Stopwatch.GetTimestamp();
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => OpenCapture(started));
                }
                return 1;
            }
        }
        return Native.CallNextHookEx(hook, code, message, data);
    }

    private static ModifierKeys CurrentModifiers()
    {
        static bool Down(int key) => Native.GetAsyncKeyState(key) < 0;
        var value = ModifierKeys.None;
        if (Down(0x10)) value |= ModifierKeys.Shift;
        if (Down(0x11)) value |= ModifierKeys.Control;
        if (Down(0x12)) value |= ModifierKeys.Alt;
        if (Down(0x5B) || Down(0x5C)) value |= ModifierKeys.Windows;
        return value;
    }

    private async void OpenCapture(long started)
    {
        try
        {
            var (settings, desktop) = await Task.Run(() =>
            {
                var config = CaptureSettings.Load(configPath);
                return (config, DesktopCapture.Grab());
            });
            Trace($"snapshot {desktop.Bounds} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms");
            var window = new SelectionWindow(desktop, settings, Trace);
            overlay = window;
            window.Closed += (_, _) => overlay = null;
            window.ContentRendered += (_, _) =>
                Trace($"overlay {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms");
            try { window.Show(); }
            catch { overlay = null; throw; }
        }
        catch (Exception error)
        {
            Trace(error.ToString());
            MessageBox.Show(error.Message, "InferShot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { opening = false; }
    }

    private void Trace(string message)
    {
        if (tracePath is null) return;
        try { File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
