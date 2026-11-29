using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Infershot;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "InferShot 2";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string { Length: > 0 } || LegacyShortcut() is not null;
    }

    public static void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            var executable = Environment.ProcessPath ?? throw new IOException("Could not locate InferShot.exe.");
            key.SetValue(RunName, $"\"{executable}\"", RegistryValueKind.String);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (LegacyShortcut() is { } shortcut) File.Delete(shortcut);
            key?.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }

    private static string? LegacyShortcut()
    {
        var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (startup.Length == 0) return null;
        var shortcut = Path.Combine(startup, "InferShot.lnk");
        if (!File.Exists(shortcut)) return null;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return null;

        dynamic? shell = null;
        dynamic? link = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            link = shell?.CreateShortcut(shortcut);
            if (link is null) return null;
            string target = link.TargetPath;
            return string.Equals(Path.GetFileName(target), "InferShot.exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(target) && FileVersionInfo.GetVersionInfo(target).ProductName == "InferShot" ? shortcut : null;
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
}
