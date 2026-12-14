using System.IO;

namespace PDFWorkset.Models;

public sealed class FileItem
{
    public FileItem(string path, string? displayFolder = null)
    {
        Path = path;
        Folder = displayFolder ?? System.IO.Path.GetDirectoryName(path) ?? string.Empty;
    }

    public string Path { get; }

    public string DisplayName => System.IO.Path.GetFileName(Path);

    public string Folder { get; }
}
