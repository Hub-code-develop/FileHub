using System;
using System.Runtime.InteropServices;

namespace FileHub.Desktop.Platform;

/// <summary>
/// Thin wrappers over LaunchServices / CoreFoundation, the only Apple API that can make this app
/// the default handler for a content type without shipping a helper installer.
///
/// Everything here takes and returns managed strings; the CFString lifetime stays inside this
/// class so callers cannot leak or double-release.
/// </summary>
internal static class MacLaunchServices
{
    private const string CoreServices =
        "/System/Library/Frameworks/CoreServices.framework/CoreServices";

    private const string CoreFoundation =
        "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>kCFStringEncodingUTF8.</summary>
    private const uint EncodingUtf8 = 0x08000100;

    /// <summary>kLSRolesAll — viewer, editor and shell roles in one mask.</summary>
    private const uint RolesAll = 0xFFFFFFFF;

    /// <summary>noErr.</summary>
    public const int NoError = 0;

    /// <summary>
    /// Makes this bundle the default handler for a uniform type identifier
    /// (e.g. "public.plain-text"). Returns the OSStatus, 0 on success.
    /// </summary>
    public static int SetDefaultHandler(string uti, string bundleId)
    {
        using var contentType = CfStringRef.Create(uti);
        using var handler = CfStringRef.Create(bundleId);
        return LSSetDefaultRoleHandlerForContentType(contentType.Handle, RolesAll, handler.Handle);
    }

    /// <summary>Bundle identifier currently registered as the default handler, or null.</summary>
    public static string? GetDefaultHandler(string uti)
    {
        using var contentType = CfStringRef.Create(uti);
        var handler = LSCopyDefaultRoleHandlerForContentType(contentType.Handle, RolesAll);
        if (handler == IntPtr.Zero) return null;
        try
        {
            return CfStringRef.Read(handler);
        }
        finally
        {
            CFRelease(handler);
        }
    }

    /// <summary>Makes this bundle the handler for a URL scheme such as "filehub".</summary>
    public static int SetUrlSchemeHandler(string scheme, string bundleId)
    {
        using var urlScheme = CfStringRef.Create(scheme);
        using var handler = CfStringRef.Create(bundleId);
        return LSSetDefaultHandlerForURLScheme(urlScheme.Handle, handler.Handle);
    }

    /// <summary>
    /// The UTI LaunchServices assigns to a file name extension. Dynamic identifiers ("dyn.*") are
    /// per-application guesses with no shared meaning, so they are reported as null.
    /// </summary>
    public static string? UtiForExtension(string extension)
    {
        using var tagClass = CfStringRef.Create("public.filename-extension");
        using var tag = CfStringRef.Create(extension.TrimStart('.'));
        var uti = UTTypeCreatePreferredIdentifierForTag(tagClass.Handle, tag.Handle, IntPtr.Zero);
        if (uti == IntPtr.Zero) return null;
        try
        {
            var value = CfStringRef.Read(uti);
            return value is not null && !value.StartsWith("dyn.", StringComparison.Ordinal) ? value : null;
        }
        finally
        {
            CFRelease(uti);
        }
    }

    /// <summary>
    /// Claims the default role through NSWorkspace (macOS 12+), the API Apple actually honours.
    ///
    /// The deprecated LSSetDefaultRoleHandlerForContentType still returns noErr on macOS 26/27 but
    /// changes nothing — verified on this machine: 42 UTIs "applied", the handler for
    /// public.plain-text stayed TextEdit. NSWorkspace is asynchronous, so callers must read the
    /// handler back instead of trusting a return value; the completion handler is nil on purpose
    /// (there is nothing useful to do in a callback that cannot touch the UI thread).
    /// </summary>
    public static bool SetDefaultApplication(string bundlePath, string uti)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(12)) return false;

        var pool = ObjC.PushPool();
        try
        {
            var workspace = ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Selector("sharedWorkspace"));
            if (workspace == IntPtr.Zero) return false;

            var applicationUrl = ObjC.Send1(ObjC.Class("NSURL"), ObjC.Selector("fileURLWithPath:"), ObjC.String(bundlePath));
            var contentType = ObjC.Send1(ObjC.Class("UTType"), ObjC.Selector("typeWithIdentifier:"), ObjC.String(uti));
            if (applicationUrl == IntPtr.Zero || contentType == IntPtr.Zero) return false;

            ObjC.SendVoid3(workspace,
                ObjC.Selector("setDefaultApplicationAtURL:toOpenContentType:completionHandler:"),
                applicationUrl, contentType, IntPtr.Zero);
            return true;
        }
        finally
        {
            ObjC.PopPool(pool);
        }
    }

    /// <summary>Same, for a URL scheme such as "filehub".</summary>
    public static bool SetDefaultUrlHandler(string bundlePath, string scheme)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(12)) return false;

        var pool = ObjC.PushPool();
        try
        {
            var workspace = ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Selector("sharedWorkspace"));
            if (workspace == IntPtr.Zero) return false;

            var applicationUrl = ObjC.Send1(ObjC.Class("NSURL"), ObjC.Selector("fileURLWithPath:"), ObjC.String(bundlePath));
            if (applicationUrl == IntPtr.Zero) return false;

            ObjC.SendVoid3(workspace,
                ObjC.Selector("setDefaultApplicationAtURL:toOpenURLsWithScheme:completionHandler:"),
                applicationUrl, ObjC.String(scheme), IntPtr.Zero);
            return true;
        }
        finally
        {
            ObjC.PopPool(pool);
        }
    }

    /// <summary>
    /// Asks LaunchServices to re-read the bundle's Info.plist. Without this a newly installed or
    /// edited bundle can stay invisible to "Open With" until the next login.
    /// </summary>
    public static bool ReregisterBundle(string bundlePath)
    {
        foreach (var tool in new[]
                 {
                     "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister",
                     "/System/Library/Frameworks/CoreServices.framework/Versions/A/Frameworks/LaunchServices.framework/Versions/A/Support/lsregister"
                 })
        {
            if (!System.IO.File.Exists(tool)) continue;
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool)
                {
                    ArgumentList = { "-f", bundlePath },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                process?.WaitForExit(4000);
                return process is null || process.ExitCode == 0;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Sandboxed or locked down: the call below still works when the bundle is known.
            }
        }
        return false;
    }

    /// <summary>
    /// The .app directory this process runs from, found by walking up from the executable.
    /// Returns null for a plain "dotnet run" layout, which has no bundle to register.
    /// </summary>
    public static string? BundlePath
    {
        get
        {
            var directory = AppContext.BaseDirectory;
            for (var i = 0; i < 6 && !string.IsNullOrEmpty(directory); i++)
            {
                if (directory.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return directory;
                directory = System.IO.Path.GetDirectoryName(directory.TrimEnd('/'));
            }
            return null;
        }
    }

    /// <summary>Owns a CFString for the duration of a using block.</summary>
    private readonly struct CfStringRef : IDisposable
    {
        public IntPtr Handle { get; }

        private CfStringRef(IntPtr handle) => Handle = handle;

        public static CfStringRef Create(string value)
            => new(CFStringCreateWithCString(IntPtr.Zero, value, EncodingUtf8));

        public static string? Read(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return null;
            var buffer = new byte[1024];
            return CFStringGetCString(handle, buffer, buffer.Length, EncodingUtf8)
                ? System.Text.Encoding.UTF8.GetString(buffer).TrimEnd('\0')
                : null;
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) CFRelease(Handle);
        }
    }

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string value, uint encoding);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFStringGetCString(IntPtr value, byte[] buffer, long bufferSize, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);

    [DllImport(CoreServices)]
    private static extern int LSSetDefaultRoleHandlerForContentType(IntPtr contentType, uint roles, IntPtr handler);

    [DllImport(CoreServices)]
    private static extern IntPtr LSCopyDefaultRoleHandlerForContentType(IntPtr contentType, uint roles);

    [DllImport(CoreServices)]
    private static extern int LSSetDefaultHandlerForURLScheme(IntPtr urlScheme, IntPtr handler);

    [DllImport(CoreServices)]
    private static extern IntPtr UTTypeCreatePreferredIdentifierForTag(IntPtr tagClass, IntPtr tag, IntPtr conformingTo);
}

/// <summary>
/// The two objc_msgSend shapes this file needs. AppKit is already initialized inside the Avalonia
/// process, so calling NSWorkspace here is safe; a standalone CLI process must not (AppKit's
/// singleton init crashes without an NSApplication — observed while testing this API).
/// </summary>
internal static class ObjC
{
    private const string LibObjC = "/usr/lib/libobjc.A.dylib";

    public static IntPtr Class(string name) => objc_getClass(name);

    public static IntPtr Selector(string name) => sel_registerName(name);

    /// <summary>
    /// An NSString for a managed string. Selctors such as fileURLWithPath: take an object, not a
    /// char*: passing raw UTF-8 there crashes inside objc_msgSend on the first dereference.
    /// </summary>
    public static IntPtr String(string value)
        => SendString(Class("NSString"), Selector("stringWithUTF8String:"), value);

    /// <summary>Autorelease pool for the strings above; required off the main thread.</summary>
    public static IntPtr PushPool() => objc_autoreleasePoolPush();

    public static void PopPool(IntPtr pool) => objc_autoreleasePoolPop(pool);

    [DllImport(LibObjC)]
    public static extern IntPtr objc_getClass(string name);

    [DllImport(LibObjC)]
    public static extern IntPtr sel_registerName(string name);

    [DllImport(LibObjC)]
    private static extern IntPtr objc_autoreleasePoolPush();

    [DllImport(LibObjC)]
    private static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    public static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    public static extern IntPtr Send1(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendString(IntPtr receiver, IntPtr selector,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    public static extern void SendVoid3(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second, IntPtr third);
}
