using System;
using System.Diagnostics;
using System.IO;
using Murmur.Core.Transcription;

namespace Murmur.App;

/// <summary>
/// Finds geniex.exe and starts `geniex serve` hidden, with
/// GGML_HEXAGON_HOSTBUF=0 as the M1 gate did. GenieX keeps running after
/// Murmur quits, so the model stays loaded for the next start.
/// </summary>
internal sealed class GenieXLauncher : IGenieXLauncher
{
    public string? Find(string? configuredPath) =>
        GeniexLocator.Find(configuredPath, File.Exists, Environment.GetEnvironmentVariable);

    public void Launch(string exePath)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
        };
        psi.ArgumentList.Add("serve");
        psi.ArgumentList.Add("--think=false");
        psi.Environment["GGML_HEXAGON_HOSTBUF"] = "0";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("geniex.exe did not start");
        Log.Write($"Started GenieX: {exePath} serve --think=false (pid {p.Id}, GGML_HEXAGON_HOSTBUF=0)");
    }
}
