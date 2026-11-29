using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using FileHub.Desktop.Services;
using FileHub.Desktop.Views;

namespace FileHub.Desktop;

public partial class App : Application
{
    private static bool _activationAttached;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Subscribe before the window exists: on macOS the open-document Apple event for a cold
        // launch can be delivered during startup, and losing it would silently drop the file.
        AttachActivation();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Apply the saved theme before the first window is realized, otherwise a dark-theme user
        // sees a light flash on every launch.
        SetTheme(FileHub.Desktop.Services.Preferences.Current.ThemeMode);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
        }

        AttachActivation();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// macOS delivers "open with FileHub" and filehub:// links as Apple events to the *running*
    /// instance rather than as argv; Avalonia exposes them through IActivatableLifetime, which the
    /// platform registers as an application feature. The desktop lifetime does not implement it
    /// (ClassicDesktopStyleApplicationLifetime has no activation members) and AvaloniaLocator is
    /// no longer public in Avalonia 12, so TryGetFeature is the supported way in.
    /// </summary>
    private static void AttachActivation()
    {
        if (_activationAttached) return;

        var lifetime = Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;
        if (lifetime is null)
        {
            OpenTrace.Note("activation: IActivatableLifetime unavailable, OS document events will be ignored");
            return;
        }

        _activationAttached = true;
        lifetime.Activated += OnActivated;
        OpenTrace.Note($"activation: listening via {lifetime.GetType().Name}");
    }

    /// <summary>Routes OS activations into the same open path as a command-line argument.</summary>
    private static void OnActivated(object? sender, ActivatedEventArgs e)
    {
        // Background activations fire on every app switch; only the ones carrying a request are
        // worth a line in the open log.
        if (e.Kind is ActivationKind.File or ActivationKind.OpenUri or ActivationKind.Reopen)
            OpenTrace.Note($"activation: {e.Kind}");

        switch (e)
        {
            case FileActivatedEventArgs files:
                foreach (var file in files.Files)
                {
                    if (file.TryGetLocalPath() is { Length: > 0 } path) ExternalOpen.Deliver(path);
                }
                break;

            case ProtocolActivatedEventArgs protocol:
                ExternalOpen.Deliver(protocol.Uri);
                break;
        }
    }

    /// <summary>Switch between system / light / dark themes.</summary>
    public void SetTheme(string mode)
    {
        RequestedThemeVariant = mode switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    /// <summary>
    /// Rebuild the main window so x:Static localized strings are re-evaluated.
    /// ShellViewModel is a singleton, so every open tab survives the rebuild.
    /// </summary>
    public void RestartMainWindow()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var previous = desktop.MainWindow;
            desktop.MainWindow = new MainWindow();
            desktop.MainWindow.Show();
            previous?.Close();
        }
    }
}
