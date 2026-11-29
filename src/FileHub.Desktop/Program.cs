using Avalonia;
using FileHub.Desktop.Platform;
using FileHub.Desktop.Services;

namespace FileHub.Desktop;

internal static class Program
{
    /// <summary>
    /// First target passed on the command line or through a filehub:// link, consumed by the
    /// first tab. Kept as static state because Avalonia's lifetime gives no channel for startup
    /// arguments.
    /// </summary>
    public static string? StartupPath { get; private set; }

    /// <summary>Every startup target, in order. The extras open as additional tabs.</summary>
    public static IReadOnlyList<string> StartupPaths { get; private set; } = [];

    /// <summary>True when the launch came from the OS (link) rather than a shell command.</summary>
    public static bool IsDeepLink { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // Association work is a one-shot maintenance call: register, then exit without a window.
        // Used by installers and by the "set as default" button, which spawns itself that way.
        if (TryRunAssociationCommand(args, out var exitCode)) return exitCode;

        StartupPaths = ParseStartupTargets(args, out var deepLink);
        StartupPath = StartupPaths.FirstOrDefault();
        IsDeepLink = deepLink;

        // Extra targets from the same launch line (filehub a.txt b.txt) become tabs once the first
        // window is up; the first one is consumed by EnsureFirstTab, so it is marked as opened here
        // — macOS delivers the same files again as an open-document event for the same launch.
        ExternalOpen.Suppress([StartupPath]);
        ExternalOpen.Deliver(StartupPaths.Skip(1));

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect();

    /// <summary>
    /// "filehub --register" writes the OS association, "filehub --set-default" also claims the
    /// default handler role. Both are no-ops on a platform whose registration lives in metadata
    /// that only the packager can write.
    /// </summary>
    private static bool TryRunAssociationCommand(string[] args, out int exitCode)
    {
        exitCode = 0;
        var setDefault = args.Any(a => a.Equals("--set-default", StringComparison.OrdinalIgnoreCase));
        var register = setDefault || args.Any(a => a.Equals("--register", StringComparison.OrdinalIgnoreCase));
        if (!register) return false;

        var outcome = setDefault ? DocumentAssociation.SetAsDefault() : DocumentAssociation.Register();
        Console.WriteLine($"FileHub: {(outcome.Success ? "ok" : "failed")} - {outcome.Detail}");
        if (setDefault)
            Console.WriteLine($"FileHub: default handler is now {(DocumentAssociation.IsDefault ? "FileHub" : "another app")}");
        exitCode = outcome.Success ? 0 : 1;
        return true;
    }

    /// <summary>
    /// Accepts paths ("filehub &lt;path&gt;", also several at once), "filehub
    /// filehub://open?path=&lt;url-encoded&gt;", a bare "filehub://&lt;path&gt;" and a file:// URL.
    /// Unknown flags are ignored so the app still starts from a shortcut.
    /// </summary>
    private static IReadOnlyList<string> ParseStartupTargets(string[] args, out bool deepLink)
    {
        deepLink = false;
        var targets = new List<string>();
        string? linkTarget = null;

        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith('-')) continue;

            if (DeepLink.IsLink(raw))
            {
                var target = DeepLink.Target(raw);
                if (!string.IsNullOrEmpty(target)) linkTarget = target;
                deepLink = true;
                continue;
            }

            if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.IsFile) targets.Add(uri.LocalPath);
                deepLink = true;
                continue;
            }

            try
            {
                var full = Path.GetFullPath(raw);
                if (Directory.Exists(full) || File.Exists(full)) targets.Add(full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Not a usable path; keep looking.
            }
        }

        // A link is an explicit "open this" request, so it leads the queue regardless of the order
        // the shell listed its arguments in.
        if (linkTarget is not null) targets.Insert(0, linkTarget);
        return targets;
    }
}
