using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Infershot;

// The capture renderer owns full-desktop native surfaces. Its process ends with the frame.
internal sealed class CaptureWorker(Process process) : IDisposable
{
    public bool IsRunning => !process.HasExited;
    public int ProcessId { get; } = process.Id;

    public static async Task<CaptureWorker> StartAsync(string configPath, string? tracePath, long started)
    {
        var launch = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        launch.ArgumentList.Add("--capture-worker");
        launch.ArgumentList.Add(started.ToString(CultureInfo.InvariantCulture));
        launch.ArgumentList.Add("--config");
        launch.ArgumentList.Add(configPath);
        if (tracePath is not null)
        {
            launch.ArgumentList.Add("--trace");
            launch.ArgumentList.Add(tracePath);
        }

        var process = Process.Start(launch) ?? throw new InvalidOperationException("Could not start capture.");
        var worker = new CaptureWorker(process);
        try
        {
            var ready = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (ready != "ready") throw new InvalidOperationException("The capture window failed to open.");
            return worker;
        }
        catch
        {
            worker.Dispose();
            throw;
        }
    }

    public async Task<bool> HideAsync()
    {
        if (!Send("hide")) return false;
        return await process.StandardOutput.ReadLineAsync() == "hidden";
    }

    public void Resume() => Send("resume");

    public Task CloseAsync()
    {
        Send("close");
        return process.WaitForExitAsync();
    }

    private bool Send(string command)
    {
        if (!IsRunning) return false;
        try
        {
            process.StandardInput.WriteLine(command);
            return true;
        }
        catch (IOException) { return false; }
    }

    public void Dispose()
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        finally { process.Dispose(); }
    }
}
