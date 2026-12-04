using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace FileHub.Desktop.Services;

/// <summary>
/// Bridges FileHub's own clipboard with the operating system one, so files can be copied from
/// FileHub into Finder / Explorer and the other way round.
///
/// The in-app <see cref="FileHub.Files.Services.FileClipboard"/> stays the source of truth for
/// cut-vs-copy semantics - a pasteboard entry cannot express "move", and moving is only safe when
/// the drop target is FileHub itself. The OS clipboard is therefore a transport for other apps,
/// plus a fallback source when the user copies files somewhere else.
/// </summary>
internal static class SystemClipboard
{
    /// <summary>Publishes file URLs so another app sees real files rather than a list of paths.</summary>
    public static async Task PublishAsync(IClipboard? clipboard, IStorageProvider? storage,
        IReadOnlyList<string> paths)
    {
        if (clipboard is null || storage is null || paths.Count == 0) return;

        try
        {
            var transfer = new DataTransfer();
            foreach (var path in paths)
            {
                // One transfer item per file: DataFormat.File carries a single item, and Finder
                // reads the pasteboard as a list of URL objects.
                var item = Directory.Exists(path)
                    ? (IStorageItem?)await storage.TryGetFolderFromPathAsync(path)
                    : await storage.TryGetFileFromPathAsync(path);
                if (item is not null) transfer.Add(DataTransferItem.CreateFile(item));
            }

            if (transfer.Items.Count == 0) return;
            await clipboard.SetDataAsync(transfer);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A clipboard the platform refuses to own is never fatal; paste falls back to the
            // in-app clipboard.
            Debug.WriteLine($"clipboard publish failed: {ex.Message}");
        }
    }

    /// <summary>Local file paths currently on the OS clipboard; empty for text or unknown data.</summary>
    public static async Task<string[]> ReadPathsAsync(IClipboard? clipboard)
    {
        if (clipboard is null) return [];

        try
        {
            var items = await clipboard.TryGetValuesAsync(DataFormat.File);
            if (items is null) return [];

            return items.Select(x => x.TryGetLocalPath())
                .OfType<string>()
                .Where(p => File.Exists(p) || Directory.Exists(p))
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"clipboard read failed: {ex.Message}");
            return [];
        }
    }
}
