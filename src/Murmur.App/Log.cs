using System;
using System.Globalization;
using System.IO;

namespace Murmur.App;

/// <summary>
/// Small local log at %LocalAppData%\Murmur\logs\murmur.log, for
/// troubleshooting. It never records what was dictated, and never leaves
/// the laptop. Rolls over to murmur.old.log at 1 MB.
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Murmur", "logs");

    public static string FilePath => Path.Combine(Folder, "murmur.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_000_000)
                    File.Move(FilePath, Path.Combine(Folder, "murmur.old.log"), overwrite: true);
                File.AppendAllText(FilePath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + message + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
