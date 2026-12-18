using System;
using System.Diagnostics;
using System.IO;
using Murmur.Core.Transcription;

namespace Murmur.App;

/// <summary>
/// Finds geniex.exe and starts `geniex serve` hidden. Since Dec 18 it starts
/// without GGML_HEXAGON_HOSTBUF=0 (audio is read about 35% faster); the
/// supervisor asks for the workaround again if that server fails. GenieX keeps
/// running after Murmur quits, so the model stays loaded for the next start.
/// </summary>
internal sealed class GenieXLauncher : IGenieXLauncher
{
    public string? Find(string? configuredPath) =>
        GeniexLocator.Find(configuredPath, File.Exists, Environment.GetEnvironmentVariable);

    public IStartedServer Launch(string exePath, bool hostBufWorkaround)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
        };
        psi.ArgumentList.Add("serve");
        psi.ArgumentList.Add("--think=false");
        // Murmur's own environment may carry the variable; set or clear it explicitly.
        if (hostBufWorkaround) psi.Environment["GGML_HEXAGON_HOSTBUF"] = "0";
        else psi.Environment.Remove("GGML_HEXAGON_HOSTBUF");
        var p = Process.Start(psi) ?? throw new InvalidOperationException("geniex.exe did not start");
        Log.Write($"Started GenieX: {exePath} serve --think=false (pid {p.Id}, " +
            (hostBufWorkaround ? "GGML_HEXAGON_HOSTBUF=0" : "without GGML_HEXAGON_HOSTBUF") + ")");
        return new Started(p);
    }

    private sealed class Started(Process process) : IStartedServer
    {
        public bool HasExited
        {
            get { try { return process.HasExited; } catch { return true; } }
        }

        public void Stop()
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            finally { process.Dispose(); }
        }
    }
}
