using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Infershot;

internal sealed partial class Program : Application
{
    private readonly Native.HookProc hookCallback;
    private nint hook;
    private bool swallowing;
    private bool opening;
    private bool swallowingHelp;
    private bool switchingToHelp;
    private bool exiting;
    private CaptureWorker? overlay;
    private GalleryWindow? gallery;
    private SettingsWindow? setup;
    private HelpWindow? help;
    private TrayIcon? tray;
    private bool showSettingsOnStartup;
    private long? captureStarted;
    private readonly HashSet<string> gallerySelection = new(StringComparer.OrdinalIgnoreCase);
    private string configPath = CaptureSettings.DefaultPath;
    private string? tracePath;
    private ModifierKeys captureModifiers;
    private ModifierKeys fullscreenModifiers;
    private ModifierKeys galleryModifiers;

    private Program()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        hookCallback = OnKeyboard;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--close-installed"])
        {
            Environment.ExitCode = CloseInstalledCopy();
            return;
        }

        var app = new Program();
        try
        {
            var shortcut = app.Configure(args);
            if (app.captureStarted.HasValue)
            {
                app.Run();
                return;
            }
            using var instance = new Mutex(true, @"Local\InferShot.Wpf", out var first);
            if (!first)
            {
                if (app.showSettingsOnStartup) TrayIcon.RequestSettings();
                return;
            }
            app.InitializeSettings(shortcut);
            app.Run();
        }
        catch (Exception error)
        {
            app.Trace(error.ToString());
            MessageBox.Show(error.Message, "InferShot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static int CloseInstalledCopy()
    {
        var self = Environment.ProcessPath!;
        using var current = Process.GetCurrentProcess();
        var started = Stopwatch.GetTimestamp();
        do
        {
            var found = false;
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(self)))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == current.Id || process.SessionId != current.SessionId ||
                            !string.Equals(process.MainModule?.FileName, self, StringComparison.OrdinalIgnoreCase))
                            continue;
                        found = true;
                        TrayIcon.RequestExit(process.Id);
                    }
                    catch (InvalidOperationException) { } // Already exited.
                    catch (Win32Exception) when (process.HasExited) { }
                }
            }
            if (!found) return 0;
            Thread.Sleep(100);
        } while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(15));
        return 1;
    }

    private async void ExitGracefully()
    {
        if (exiting) return;
        exiting = true;
        try
        {
            while (opening || switchingToHelp || gallery?.Busy == true || setup?.Busy == true)
                await Task.Delay(25);
            if (overlay?.IsRunning == true) await overlay.CloseAsync();
            Shutdown();
        }
        catch (Exception error)
        {
            Trace($"exit failed: {error}");
            exiting = false;
        }
    }

    private Shortcut? Configure(string[] args)
    {
        Shortcut? shortcut = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--settings") { showSettingsOnStartup = true; continue; }
            if (i + 1 == args.Length) throw new ArgumentException($"Missing value for {args[i]}.");
            switch (args[i])
            {
                case "--config": configPath = Path.GetFullPath(args[++i]); break;
                case "--hotkey": shortcut = Shortcut.Parse(args[++i]); break;
                case "--trace": tracePath = Path.GetFullPath(args[++i]); break;
                case "--capture-worker": captureStarted = long.Parse(args[++i], CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"Unknown argument {args[i]}.");
            }
        }
        return shortcut;
    }

    private void InitializeSettings(Shortcut? shortcut)
    {
        try { CaptureSettings.MigrateStamps(configPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace($"stamp migration deferred: {error.Message}");
        }
        var settings = CaptureSettings.Load(configPath);
        var capture = shortcut ?? settings.Capture;
        if (capture.Key != Key.PrintScreen)
            throw new ArgumentException("The capture shortcut must use PrintScreen.");
        captureModifiers = capture.Modifiers;
        fullscreenModifiers = settings.Fullscreen.Modifiers;
        galleryModifiers = settings.Manager.Modifiers;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (captureStarted is { } started)
        {
            Dispatcher.BeginInvoke(() => RunCaptureWorker(started));
            return;
        }
        hook = Native.SetWindowsHookEx(13, hookCallback, Native.GetModuleHandle(0), 0);
        if (hook == 0) throw new Win32Exception();
        tray = new TrayIcon(OpenSettings, OpenHelp, ExitGracefully, Trace);
        StartUpdateChecks();
        Trace("ready");
        if (showSettingsOnStartup) Dispatcher.BeginInvoke(OpenSettings);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        StopUpdateChecks();
        if (hook != 0) Native.UnhookWindowsHookEx(hook);
        overlay?.Dispose();
        tray?.Dispose();
        base.OnExit(e);
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code < 0)
            return Native.CallNextHookEx(hook, code, message, data);
        var key = Marshal.ReadInt32(data);
        if (key == 0x70 && HandleHelpKey((int)message)) return 1;
        if (key != 0x2C)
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
            var modifiers = CurrentModifiers();
            if (setup is { IsRecording: true } editor)
            {
                swallowing = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => editor.RecordPrintScreen(modifiers));
                return 1;
            }
            if (modifiers == galleryModifiers || modifiers == captureModifiers || modifiers == fullscreenModifiers)
            {
                swallowing = true;
                var manager = modifiers == galleryModifiers;
                if (!opening && !switchingToHelp && !exiting && (manager || overlay?.IsRunning != true) &&
                    gallery?.Busy != true && setup?.Busy != true)
                {
                    opening = true;
                    var started = Stopwatch.GetTimestamp();
                    var fullscreen = !manager && modifiers != captureModifiers;
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                    {
                        if (manager) OpenGallery();
                        else if (fullscreen) SaveMonitor();
                        else OpenCapture(started);
                    });
                }
                return 1;
            }
        }
        return Native.CallNextHookEx(hook, code, message, data);
    }

    private bool HandleHelpKey(int message)
    {
        if (message is 0x101 or 0x105)
        {
            var handled = swallowingHelp;
            swallowingHelp = false;
            return handled;
        }
        if (message is not (0x100 or 0x104)) return false;
        if (swallowingHelp) return true;
        if (exiting) return false;
        if (CurrentModifiers() != ModifierKeys.None) return false;
        if (setup?.IsRecording == true) return false;

        var foreground = Native.GetForegroundWindow();
        if (!Native.IsWindowVisible(foreground)) return false;
        Native.GetWindowThreadProcessId(foreground, out var owner);
        if (owner == 0 || (owner != Environment.ProcessId && owner != overlay?.ProcessId)) return false;
        swallowingHelp = true;
        Dispatcher.BeginInvoke(() => SwitchToHelp(foreground, owner));
        return true;
    }

    private async void SwitchToHelp(nint foreground, uint owner)
    {
        if (switchingToHelp) return;
        switchingToHelp = true;
        try
        {
            // Native file pickers and message boxes run a modal loop outside WPF.
            var nativeDialog = owner == Environment.ProcessId
                ? HwndSource.FromHwnd(foreground)?.RootVisual is not Window
                : Native.GetWindow(foreground, 4) != 0; // GW_OWNER
            if (nativeDialog && Native.IsWindow(foreground))
            {
                Native.PostMessage(foreground, 0x0010, 0, 0); // WM_CLOSE
                var started = Stopwatch.GetTimestamp();
                while (Native.IsWindow(foreground))
                {
                    if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(3))
                        throw new InvalidOperationException("The active dialog did not close.");
                    await Task.Delay(25);
                }
            }

            while (opening || setup?.Busy == true || gallery?.Busy == true) await Task.Delay(25);
            if (overlay is { } worker)
            {
                if (worker.IsRunning) await worker.CloseAsync();
                if (overlay == worker)
                {
                    overlay = null;
                    worker.Dispose();
                }
            }
            foreach (var window in Windows.Cast<Window>().Where(window => window != help).Reverse().ToArray())
                window.Close();
            OpenHelp();
        }
        catch (Exception error)
        {
            Trace($"F1 failed: {error}");
        }
        finally { switchingToHelp = false; }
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
            var hideWindow = gallery is not null || setup?.IsVisible == true;
            gallery?.Close();
            setup?.Hide();
            overlay?.Dispose();
            overlay = null;
            if (hideWindow) await Task.Run(() => Native.DwmFlush());
            overlay = await CaptureWorker.StartAsync(configPath, tracePath, started);
        }
        catch (Exception error)
        {
            Trace(error.ToString());
            MessageBox.Show(error.Message, "InferShot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { opening = false; }
    }

    private async void SaveMonitor()
    {
        string? savedPath = null;
        try
        {
            var bounds = Native.MonitorAtCursor();
            var hideWindow = gallery is not null || setup?.IsVisible == true || help?.IsVisible == true;
            gallery?.Close();
            setup?.Hide();
            help?.Hide();
            var (image, path, copy) = await Task.Run(() =>
            {
                if (hideWindow) Native.DwmFlush();
                var settings = CaptureSettings.Load(configPath);
                var image = DesktopCapture.Grab(bounds).Image;
                return (image, CaptureOutput.Save(image, settings), settings.Copy);
            });
            savedPath = path;
            Trace($"monitor saved {bounds} {path}");
            if (copy) await CaptureOutput.CopySavedAsync(image, path);
        }
        catch (Exception error)
        {
            Trace($"monitor capture failed: {error}");
            var title = savedPath is null ? "Save screenshot" : "Copy screenshot";
            MessageBox.Show(error.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { opening = false; }
    }

    private async void RunCaptureWorker(long started)
    {
        try
        {
            var (settings, desktop) = await Task.Run(() =>
            {
                var config = CaptureSettings.Load(configPath);
                return (config, DesktopCapture.Grab());
            });
            Trace($"capture worker {Environment.ProcessId}");
            Trace($"snapshot {desktop.Bounds} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms");
            var window = new SelectionWindow(desktop, settings, Trace);
            window.Closed += (_, _) => Shutdown();
            window.ContentRendered += (_, _) =>
                Trace($"overlay {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms");
            window.Show();
            Console.WriteLine("ready");
            while (await Task.Run(Console.ReadLine) is { } command)
            {
                if (command == "hide")
                {
                    window.Hide();
                    Console.WriteLine("hidden");
                }
                else if (command == "resume") window.Resume();
                else if (command == "close") window.CloseForHelp();
            }
        }
        catch (Exception error)
        {
            Trace(error.ToString());
        }
        finally { Shutdown(); }
    }

    private async void OpenGallery()
    {
        CaptureWorker? suspended = null;
        try
        {
            if (gallery is { } existing)
            {
                setup?.Hide();
                if (!existing.Activate()) Native.FocusWindow(new System.Windows.Interop.WindowInteropHelper(existing).Handle);
                return;
            }
            var area = Native.WorkAreaAtCursor();
            suspended = overlay?.IsRunning == true ? overlay : null;
            if (suspended is not null && !await suspended.HideAsync()) suspended = null;
            var (settings, scan) = await Task.Run(() =>
            {
                var config = CaptureSettings.Load(configPath);
                return (config, GalleryStorage.Read(config, Math.Max(1, GalleryWindow.TileSize(area) - 4)));
            });
            if (scan.Items.Count == 0)
            {
                gallerySelection.Clear();
                Trace("gallery empty");
                return;
            }
            var window = new GalleryWindow(settings, configPath, area, scan, gallerySelection, Trace);
            var capture = suspended;
            gallery = window;
            window.Closed += (_, _) =>
            {
                gallery = null;
                if (capture is not null)
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                    {
                        if (overlay == capture && gallery is null) capture.Resume();
                    });
            };
            setup?.Hide();
            try { window.Show(); }
            catch
            {
                gallery = null;
                throw;
            }
        }
        catch (Exception error)
        {
            Trace(error.ToString());
            MessageBox.Show(error.Message, WindowBrand.ManagerTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (suspended is not null && overlay == suspended && gallery is null) suspended.Resume();
            opening = false;
        }
    }

    private void OpenSettings()
    {
        if (exiting) return;
        try
        {
            if (setup is null)
            {
                var current = CaptureSettings.Load(configPath);
                var window = new SettingsWindow(configPath, current with
                {
                    Capture = current.Capture with { Modifiers = captureModifiers },
                    Fullscreen = current.Fullscreen with { Modifiers = fullscreenModifiers },
                    Manager = current.Manager with { Modifiers = galleryModifiers }
                }, ApplySettings);
                setup = window;
                window.Closed += (_, _) => setup = null;
            }
            setup.Topmost = overlay?.IsRunning == true || gallery is not null;
            setup.Show();
            if (!setup.Activate())
                Native.FocusWindow(new System.Windows.Interop.WindowInteropHelper(setup).Handle);
        }
        catch (Exception error)
        {
            Trace($"settings failed: {error.Message}");
            MessageBox.Show(error.Message, WindowBrand.SettingsTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplySettings(CaptureSettings settings)
    {
        captureModifiers = settings.Capture.Modifiers;
        fullscreenModifiers = settings.Fullscreen.Modifiers;
        galleryModifiers = settings.Manager.Modifiers;
        help?.ShowShortcuts(settings);
        if (gallery?.Busy == false) gallery.Close();
        Trace("settings applied");
    }

    private void OpenHelp()
    {
        if (exiting) return;
        try
        {
            var settings = CaptureSettings.Load(configPath);
            if (help is null)
            {
                help = new HelpWindow();
                help.Closed += (_, _) => help = null;
            }
            help.ShowShortcuts(settings with
            {
                Capture = settings.Capture with { Modifiers = captureModifiers },
                Fullscreen = settings.Fullscreen with { Modifiers = fullscreenModifiers },
                Manager = settings.Manager with { Modifiers = galleryModifiers }
            });
            help.Topmost = overlay?.IsRunning == true || gallery is not null;
            help.Show();
            if (!help.Activate())
                Native.FocusWindow(new System.Windows.Interop.WindowInteropHelper(help).Handle);
        }
        catch (Exception error)
        {
            Trace($"help failed: {error.Message}");
            MessageBox.Show(error.Message, HelpWindow.WindowTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Trace(string message)
    {
        if (tracePath is null) return;
        try { File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
