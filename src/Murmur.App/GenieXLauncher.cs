using System;
using System.Diagnostics;
using System.IO;
using Murmur.Core.Transcription;

namespace Murmur.App;

/// <summary>
/// Finds geniex.exe and starts `geniex serve` hidden. Since Dec 18 it starts
/// without GGML_HEXAGON_HOSTBUF=0 (audio is read about 35% faster); the
/// supervisor asks for the workaround again if that server fails. It also
/// asks GenieX to keep the model loaded for 24 hours idle (default 300 s).
/// GenieX keeps running after Murmur quits, so the model stays loaded for the next start.
///
/// GenieX's output goes to %LocalAppData%\Murmur\logs\geniex.log through cmd.exe,
/// so Murmur can read the NPU lines (M5) and nothing ties GenieX to Murmur's own
/// process: a pipe would break when Murmur quits. The log level is debug, the
/// level that shows the Hexagon lines (Ethan's Dec 18 run: about 54 KB after
/// start and a few takes), or MURMUR_GENIEX_LOG (for example info) when that is set.
/// </summary>
internal sealed class GenieXLauncher : IGenieXLauncher
{
    public static string LogPath => Path.Combine(Log.Folder, "geniex.log");

    public string? Find(string? configuredPath) =>
        GeniexLocator.Find(configuredPath, File.Exists, Environment.GetEnvironmentVariable);

    public IStartedServer Launch(string exePath, bool hostBufWorkaround)
    {
        var logPath = PrepareLog();
        string level = Environment.GetEnvironmentVariable("MURMUR_GENIEX_LOG") is { Length: > 0 } l ? l : GenieXLogLevel.Default;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
            // /s takes the outer quotes off, so the inner ones (paths with spaces) survive.
            Arguments = "/d /s /c \"" + GenieXCommand.Line(exePath, GenieXLaunch.Arguments, logPath) + "\"",
        };
        // Murmur's own environment may carry the variable; set or clear it explicitly.
        if (hostBufWorkaround) psi.Environment["GGML_HEXAGON_HOSTBUF"] = "0";
        else psi.Environment.Remove("GGML_HEXAGON_HOSTBUF");
        psi.Environment["GENIEX_LOG"] = level;
        var p = Process.Start(psi) ?? throw new InvalidOperationException("geniex.exe did not start");
        Log.Write($"Started GenieX: {exePath} {string.Join(' ', GenieXLaunch.Arguments)} (pid {p.Id} via cmd, " +
            (hostBufWorkaround ? "GGML_HEXAGON_HOSTBUF=0" : "without GGML_HEXAGON_HOSTBUF") + $", log level {level}, output to {logPath})");
        return new Started(p, logPath);
    }

    /// <summary>Keeps the previous run's log as geniex.old.log; if it is still locked, uses a new name.</summary>
    private static string PrepareLog()
    {
        Directory.CreateDirectory(Log.Folder);
        try
        {
            if (File.Exists(LogPath)) File.Move(LogPath, Path.Combine(Log.Folder, "geniex.old.log"), overwrite: true);
            return LogPath;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return Path.Combine(Log.Folder, $"geniex-{DateTime.Now:yyyyMMdd-HHmmss}.log");
    }

    private sealed class Started(Process process, string logPath) : IStartedServer
    {
        public string? LogPath => logPath;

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
