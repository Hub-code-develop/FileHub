namespace FileHub.Files.Services;

public enum ClipboardOperation
{
    None,
    Copy,
    Cut
}

/// <summary>应用内剪贴板（复制/剪切的文件路径），不碰系统剪贴板。</summary>
public sealed class FileClipboard
{
    /// <summary>
    /// The one clipboard every pane and tab shares. A per-pane instance meant Ctrl+C in the left
    /// pane did nothing on Ctrl+V in the right one, even though a dual-pane window exists exactly
    /// so files can be moved between them.
    /// </summary>
    public static FileClipboard Shared { get; } = new();

    public ClipboardOperation Operation { get; private set; } = ClipboardOperation.None;
    public IReadOnlyList<string> Paths { get; private set; } = [];
    public string SourceDirectory { get; private set; } = string.Empty;

    public bool HasContent => Operation != ClipboardOperation.None && Paths.Count > 0;

    public void Set(ClipboardOperation operation, IEnumerable<string> paths, string sourceDirectory)
    {
        Operation = operation;
        Paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        SourceDirectory = sourceDirectory;
    }

    public void Clear()
    {
        Operation = ClipboardOperation.None;
        Paths = [];
        SourceDirectory = string.Empty;
    }
}
