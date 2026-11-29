using System;
using System.Diagnostics;

namespace FileHub.Desktop.Services;

/// <summary>
/// Append-only record of every path the operating system asked FileHub to open. Association bugs
/// are invisible from inside the app — the window may simply never come forward, or the file may
/// open in the wrong mode — so a one-line-per-request log is the only way to tell "the OS never
/// delivered it" from "we received it and did nothing". Rotated at 64 KB, best effort: a logging
/// failure must never break an open.
/// </summary>
internal static class OpenTrace
{
    private static readonly object Gate = new();
    private static readonly Lazy<string> Path = new(() =>
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var directory = OperatingSystem.IsMacOS()
            ? System.IO.Path.Combine(root, "Library", "Logs", "FileHub")
            : System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileHub", "logs");
        return System.IO.Path.Combine(directory, "open.log");
    });

    public static string LogPath => Path.Value;

    public static void Write(string path) => Log(path);

    /// <summary>A diagnostic line that is not a path (activation source, missing platform hook).</summary>
    public static void Note(string message) => Log("[" + message + "]");

    private static void Log(string line)
    {
        try
        {
            lock (Gate)
            {
                var file = Path.Value;
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);

                if (System.IO.File.Exists(file) && new System.IO.FileInfo(file).Length > 64 * 1024)
                    System.IO.File.Delete(file);

                System.IO.File.AppendAllText(file,
                    $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {Environment.ProcessId} {line}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Debug.WriteLine($"open trace unavailable: {ex.Message}");
        }
    }
}
