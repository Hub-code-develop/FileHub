using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FileHub.Desktop.Platform;

/// <summary>One group of file types FileHub can display in-process.</summary>
internal sealed class DocumentTypeGroup
{
    public string Name { get; init; } = "";
    public string Role { get; init; } = "Editor";
    public string Rank { get; init; } = "Alternate";
    public string[] Extensions { get; init; } = [];
    public string[] Utis { get; init; } = [];
    public string[] Mimes { get; init; } = [];
}

/// <summary>A UTI this app understands but that macOS does not declare by itself.</summary>
internal sealed class ImportedUti
{
    public string Identifier { get; init; } = "";
    public string Description { get; init; } = "";
    public string[] ConformsTo { get; init; } = [];
    public string[] Extensions { get; init; } = [];
}

/// <summary>The embedded Assets/DocumentTypes.json document.</summary>
internal sealed class DocumentTypeManifest
{
    public string UrlScheme { get; init; } = "filehub";
    public DocumentTypeGroup[] Types { get; init; } = [];
    public ImportedUti[] ImportedUtis { get; init; } = [];
}

/// <summary>
/// Result of a registration call.
/// <paramref name="Success"/> means the call did what this platform allows;
/// <paramref name="NeedsUserAction"/> marks the platforms that reserve the final confirmation for
/// the user (Windows Settings, macOS Finder). <paramref name="Detail"/> is diagnostic, never shown
/// as-is.
/// </summary>
internal readonly record struct AssociationOutcome(bool Success, bool NeedsUserAction, string Detail)
{
    public static AssociationOutcome Ok(string detail) => new(true, false, detail);
    public static AssociationOutcome NeedsUser(string detail) => new(true, true, detail);
    public static AssociationOutcome Failed(string detail) => new(false, false, detail);
}

/// <summary>
/// Registers FileHub as a handler for the document types it can actually render, and (on request)
/// makes it the system default for them.
///
/// The list lives in Assets/DocumentTypes.json, which the macOS packaging script also reads to
/// emit CFBundleDocumentTypes, so the bundle and this code can never disagree about what FileHub
/// claims. Types without a built-in viewer are deliberately absent: handing such a file back to
/// the OS while FileHub is its handler would relaunch FileHub in a loop.
/// </summary>
internal static class DocumentAssociation
{
    /// <summary>Must match CFBundleIdentifier in the generated Info.plist.</summary>
    public const string BundleId = "hub.code.FileHub";

    /// <summary>Windows ProgId. Also the Android-style "app id" shown in the registry.</summary>
    public const string ProgId = "FileHub.Document";

    /// <summary>Linux desktop entry file name.</summary>
    public const string DesktopFileName = "filehub.desktop";

    private static readonly Lazy<DocumentTypeManifest> LazyManifest = new(LoadManifest);

    public static DocumentTypeManifest Manifest => LazyManifest.Value;

    public static string UrlScheme => Manifest.UrlScheme;

    /// <summary>Every extension FileHub claims, in manifest order.</summary>
    public static IReadOnlyList<string> AllExtensions
        => Manifest.Types.SelectMany(t => t.Extensions).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Writes the OS-side registration. Idempotent; safe to call on every launch.</summary>
    public static AssociationOutcome Register()
    {
        try
        {
            if (OperatingSystem.IsMacOS()) return RegisterMac();
            if (OperatingSystem.IsWindows()) return RegisterWindows();
            if (OperatingSystem.IsLinux()) return RegisterLinux();
            return AssociationOutcome.Failed("unsupported platform");
        }
        catch (Exception ex)
        {
            return AssociationOutcome.Failed(ex.Message);
        }
    }

    /// <summary>
    /// Registers and then claims the default handler role. macOS can do this silently; Windows 10
    /// and later reserve UserChoice for the user, so the caller is expected to open Settings there.
    /// </summary>
    public static AssociationOutcome SetAsDefault()
    {
        var registered = Register();
        if (!registered.Success) return registered;

        try
        {
            if (OperatingSystem.IsMacOS()) return SetDefaultMac();
            if (OperatingSystem.IsWindows()) return OpenWindowsDefaultAppsSettings();
            if (OperatingSystem.IsLinux()) return SetDefaultLinux();
            return AssociationOutcome.Failed("unsupported platform");
        }
        catch (Exception ex)
        {
            return AssociationOutcome.Failed(ex.Message);
        }
    }

    /// <summary>True when this app currently owns the default handler role for its main types.</summary>
    public static bool IsDefault
    {
        get
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    var handler = MacLaunchServices.GetDefaultHandler("public.plain-text");
                    return string.Equals(handler, BundleId, StringComparison.OrdinalIgnoreCase);
                }

                if (OperatingSystem.IsWindows())
                {
                    using var choice = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.txt\UserChoice");
                    return string.Equals(choice?.GetValue("ProgId") as string, ProgId, StringComparison.OrdinalIgnoreCase);
                }

                if (OperatingSystem.IsLinux())
                {
                    var output = Run("xdg-mime", "query default text/plain");
                    return output?.Trim().Equals(DesktopFileName, StringComparison.OrdinalIgnoreCase) == true;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
            {
                // A locked-down registry or missing xdg-utils means "not default", not a crash.
            }
            return false;
        }
    }

    // ------------------------------------------------------------------ macOS

    private static AssociationOutcome RegisterMac()
    {
        var bundle = MacLaunchServices.BundlePath;
        if (bundle is null) return AssociationOutcome.Failed("running outside a .app bundle");

        // LaunchServices caches Info.plist; a fresh install or a rebuilt bundle would otherwise be
        // invisible to Finder's "Open With" until the next login.
        var refreshed = MacLaunchServices.ReregisterBundle(bundle);
        return AssociationOutcome.Ok(refreshed ? $"lsregister {bundle}" : $"bundle {bundle} (lsregister unavailable)");
    }

    private static AssociationOutcome SetDefaultMac()
    {
        var bundle = MacLaunchServices.BundlePath;
        if (bundle is null) return AssociationOutcome.Failed("running outside a .app bundle");

        var utis = ClaimedUtis().ToList();
        foreach (var uti in utis)
        {
            // Both are called: the deprecated core-services call is the only one older systems
            // honour, NSWorkspace is the only one macOS 12+ honours. Neither is trusted; the
            // read-back below is what decides the result.
            MacLaunchServices.SetDefaultHandler(uti, BundleId);
            MacLaunchServices.SetDefaultApplication(bundle, uti);
        }

        // filehub:// links belong to the same bundle, so claim the scheme while we are here.
        MacLaunchServices.SetUrlSchemeHandler(UrlScheme, BundleId);
        MacLaunchServices.SetDefaultUrlHandler(bundle, UrlScheme);

        // NSWorkspace reports failures only through its completion handler, and the change is
        // asynchronous, so poll the real value for a moment instead of claiming success.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (IsDefault) return AssociationOutcome.Ok($"{utis.Count} UTIs");
            System.Threading.Thread.Sleep(120);
        }

        var handler = MacLaunchServices.GetDefaultHandler("public.plain-text");
        return AssociationOutcome.NeedsUser($"default handler is still {handler ?? "unknown"}");
    }

    /// <summary>
    /// UTIs to claim on macOS: the declared ones plus whatever LaunchServices resolved from our
    /// extensions. Dynamic identifiers are skipped — they are private to the app that minted them.
    /// </summary>
    private static IEnumerable<string> ClaimedUtis()
    {
        var utis = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in Manifest.Types)
        {
            foreach (var uti in type.Utis) utis.Add(uti);
            foreach (var extension in type.Extensions)
            {
                var resolved = MacLaunchServices.UtiForExtension(extension);
                if (resolved is not null) utis.Add(resolved);
            }
        }

        return utis;
    }

    // ---------------------------------------------------------------- Windows

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static AssociationOutcome RegisterWindows()
    {
        var command = ShellOpenCommand("%1");
        var icon = $"{ExecutablePath},0";

        using var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes")
                            ?? throw new InvalidOperationException("HKCU\\Software\\Classes unavailable");

        using (var progId = classes.CreateSubKey(ProgId))
        {
            progId.SetValue(null, "FileHub document");
            progId.SetValue("FriendlyTypeName", "FileHub document");
            progId.CreateSubKey("DefaultIcon")?.SetValue(null, icon);
            progId.CreateSubKey(@"shell\open")?.SetValue("FriendlyAppName", "FileHub");
            progId.CreateSubKey(@"shell\open\command")?.SetValue(null, command);
        }

        // Registering under Applications\<exe> is what makes FileHub appear in the "Open with"
        // list even before the user picks it once.
        using (var app = classes.CreateSubKey(@"Applications\FileHub.exe"))
        {
            app.SetValue("FriendlyAppName", "FileHub");
            app.CreateSubKey(@"shell\open\command")?.SetValue(null, command);
            using var supported = app.CreateSubKey("SupportedTypes");
            foreach (var extension in AllExtensions)
                supported?.SetValue(extension, string.Empty);
        }

        foreach (var extension in AllExtensions)
        {
            using var openWith = classes.CreateSubKey($@"{extension}\OpenWithProgids");
            openWith?.SetValue(ProgId, string.Empty);
        }

        // Explorer caches association icons and verbs; without this the change shows up late.
        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        return AssociationOutcome.Ok($"HKCU\\Software\\Classes\\{ProgId}");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static AssociationOutcome OpenWindowsDefaultAppsSettings()
    {
        // Windows 10+ protects UserChoice with a per-user hash precisely so apps cannot take over
        // silently. Registration plus this page is the supported path.
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
            return AssociationOutcome.NeedsUser("opened ms-settings:defaultapps");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return AssociationOutcome.Failed(ex.Message);
        }
    }

    // ------------------------------------------------------------------ Linux

    private static AssociationOutcome RegisterLinux()
    {
        var applications = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "applications");
        Directory.CreateDirectory(applications);

        var mimes = Manifest.Types.SelectMany(t => t.Mimes).Distinct(StringComparer.Ordinal).ToArray();
        var desktop = string.Join('\n',
        [
            "[Desktop Entry]",
            "Type=Application",
            "Version=1.0",
            "Name=FileHub",
            "GenericName=File Manager",
            "Comment=Browse files and open documents",
            $"Exec={ShellOpenCommand("%F")}",
            "Terminal=false",
            "Categories=Utility;FileManager;",
            "StartupNotify=true",
            $"MimeType={string.Join(';', mimes)};",
            $"Keywords=files;folders;documents;{UrlScheme};",
            ""
        ]);

        var path = Path.Combine(applications, DesktopFileName);
        File.WriteAllText(path, desktop);

        // Let the desktop environment notice a new entry without a re-login.
        Run("update-desktop-database", applications);
        return AssociationOutcome.Ok(path);
    }

    private static AssociationOutcome SetDefaultLinux()
    {
        var mimes = Manifest.Types.SelectMany(t => t.Mimes).Distinct(StringComparer.Ordinal).ToArray();
        var output = Run("xdg-mime", $"default {DesktopFileName} {string.Join(' ', mimes)}");
        var failed = mimes.Count(m => !string.Equals(
            Run("xdg-mime", $"query default {m}")?.Trim(), DesktopFileName, StringComparison.OrdinalIgnoreCase));

        return failed == 0
            ? AssociationOutcome.Ok($"{mimes.Length} MIME types{Format(output)}")
            : AssociationOutcome.Failed($"{failed}/{mimes.Length} MIME types unchanged{Format(output)}");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Command line the OS should run to open a document. A framework-dependent build starts with
    /// the dotnet host, so the assembly has to be named explicitly.
    /// </summary>
    private static string ShellOpenCommand(string placeholder)
    {
        var exe = ExecutablePath;
        var host = Path.GetFileNameWithoutExtension(exe);
        if (host.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return $"\"{exe}\" \"{Path.Combine(AppContext.BaseDirectory, "FileHub.dll")}\" {placeholder}";
        return $"\"{exe}\" {placeholder}";
    }

    private static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FileHub");

    /// <summary>Runs a helper and returns stdout, or null when the tool is missing.</summary>
    private static string? Run(string tool, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(tool, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(4000);
            return output;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Format(string? output)
        => string.IsNullOrWhiteSpace(output) ? string.Empty : $" ({output.Trim()})";

    private static DocumentTypeManifest LoadManifest()
    {
        try
        {
            using var stream = typeof(DocumentAssociation).Assembly
                .GetManifestResourceStream("FileHub.Desktop.Assets.DocumentTypes.json");
            if (stream is null) return new DocumentTypeManifest();

            return JsonSerializer.Deserialize<DocumentTypeManifest>(stream, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new DocumentTypeManifest();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // A broken manifest must not take the whole app down; associations just stay empty.
            return new DocumentTypeManifest();
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
