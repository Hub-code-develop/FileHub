using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using FileHub.Desktop.ViewModels;

namespace FileHub.Desktop.Services;

/// <summary>
/// The single entry point for "open this path" requests that come from outside the app: command
/// line arguments, macOS document events, <c>filehub://</c> links and second instances.
///
/// Requests can arrive before the first window exists (macOS sends the open-document Apple event
/// during launch), so anything delivered early is queued and flushed once the shell says it is
/// ready. Delivery always happens on the UI thread, whichever thread raised it.
/// </summary>
internal static class ExternalOpen
{
    private static readonly object Gate = new();
    private static readonly List<string> Queue = [];
    private static readonly Dictionary<string, DateTime> Recent = new(StringComparer.Ordinal);
    private static readonly HashSet<string> AlreadyOpened = new(StringComparer.Ordinal);
    private static bool _ready;

    /// <summary>
    /// How long a path is considered "already opened". The same request can legitimately arrive
    /// twice: a shell passes paths as argv while macOS also delivers the same files as an
    /// open-document event for the same launch, so without this a two-file command line opens one
    /// of them twice.
    /// </summary>
    private static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(2);

    /// <summary>Queues a path, or opens it now when the shell is already running.</summary>
    public static void Deliver(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        lock (Gate)
        {
            if (!_ready)
            {
                Queue.Add(path);
                return;
            }
        }

        Dispatch(path);
    }

    /// <summary>Queues every path, in order.</summary>
    public static void Deliver(IEnumerable<string?> paths)
    {
        foreach (var path in paths) Deliver(path);
    }

    /// <summary>Resolves a <c>filehub://</c> or <c>file://</c> URI and queues its target.</summary>
    public static void Deliver(Uri uri) => Deliver(DeepLink.Target(uri));

    /// <summary>
    /// Marks paths the caller already opened (the first tab consumes the first startup path), so
    /// the OS copy of the same request is not opened a second time.
    /// </summary>
    public static void Suppress(IEnumerable<string?> paths)
    {
        lock (Gate)
        {
            foreach (var path in paths)
                if (!string.IsNullOrWhiteSpace(path)) AlreadyOpened.Add(path);
        }
    }

    /// <summary>
    /// Called once the first window finished loading: from now on requests open immediately and
    /// anything that arrived during startup is flushed in arrival order.
    /// </summary>
    public static void MarkReady()
    {
        string[] pending;
        lock (Gate)
        {
            if (_ready) return;
            _ready = true;
            pending = [.. Queue];
            Queue.Clear();
        }

        foreach (var path in pending) Dispatch(path);
    }

    private static void Dispatch(string path)
    {
        if (IsDuplicate(path)) return;

        OpenTrace.Write(path);
        Dispatcher.UIThread.Post(() =>
        {
            FocusMainWindow();
            _ = ShellViewModel.Current.OpenExternalAsync(path);
        });
    }

    private static bool IsDuplicate(string path)
    {
        lock (Gate)
        {
            // A path the caller already opened (the first startup target) is dropped exactly once,
            // however long the launch took. A time window would race a slow first launch.
            if (AlreadyOpened.Remove(path)) return true;

            var now = DateTime.UtcNow;

            // The list is tiny (a handful of paths per launch), so pruning on every check is cheaper
            // than scheduling a timer for it.
            foreach (var stale in Recent.Where(pair => now - pair.Value > DuplicateWindow).Select(pair => pair.Key).ToList())
                Recent.Remove(stale);

            if (Recent.TryGetValue(path, out var seen) && now - seen <= DuplicateWindow) return true;
            Recent[path] = now;
            return false;
        }
    }

    /// <summary>
    /// A document open should put the window in front. On macOS LaunchServices already activates
    /// the app; on Windows and Linux the second launch may have left it behind another window.
    /// </summary>
    private static void FocusMainWindow()
    {
        if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not { } window)
            return;

        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (!window.IsVisible) window.Show();
        window.Activate();
    }
}
