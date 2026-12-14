using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    // The original stays unchanged. Store edits separately so every object remains editable.
    private static string WritePreviewDraft(string folder, string pdf, long modified, SingleWork state)
    {
        using var input = File.OpenRead(pdf);
        if (File.GetLastWriteTimeUtc(pdf).Ticks != modified)
            throw new IOException("元のPDFが変更されています。");
        using (var document = PdfSharp.Pdf.IO.PdfReader.Open(input, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
            if (document.SecuritySettings.IsEncrypted)
                throw new InvalidOperationException("暗号化されたPDFは作業を保存できません。");
        input.Position = 0;
        Directory.CreateDirectory(folder);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state.Source)))[..20];
        var name = Path.GetFileNameWithoutExtension(state.Source);
        if (name.Length > 45) name = name[..45];
        var target = Path.Combine(folder, $"{name}-{key}.pwdraft");
        var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var content = zip.CreateEntry("source.pdf", CompressionLevel.NoCompression).Open())
                    input.CopyTo(content);
                using var metadata = zip.CreateEntry("work.json").Open();
                JsonSerializer.Serialize(metadata, state);
            }
            File.Move(temp, target, true);
            return target;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static SingleWork ReadPreviewDraft(string file, string? destination = null)
    {
        using var zip = ZipFile.OpenRead(file);
        var work = zip.GetEntry("work.json") ?? throw new InvalidDataException();
        var pdf = zip.GetEntry("source.pdf") ?? throw new InvalidDataException();
        if (work.Length > 64L * 1024 * 1024 || pdf.Length > new FileInfo(file).Length)
            throw new InvalidDataException("下書きのサイズが正しくありません。");
        using var metadata = work.Open();
        var state = JsonSerializer.Deserialize<SingleWork>(metadata) ?? throw new InvalidDataException();
        if (string.IsNullOrWhiteSpace(state.Source) || state.Order is not { Length: > 0 } ||
            state.Order.Distinct().Count() != state.Order.Length || state.Angles == null ||
            state.Text == null || state.Shapes == null || state.Properties == null) throw new InvalidDataException();
        // Never extract to a stored path or read a source path supplied in the archive.
        if (destination != null)
        {
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var content = pdf.Open();
            content.CopyTo(output);
        }
        return state;
    }

    private async Task<string?> PickPreviewDraft(Window owner, string folder, string legacy)
    {
        var paths = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.pwdraft").ToList() : new List<string>();
        if (File.Exists(legacy)) paths.Add(legacy);
        paths = paths.OrderByDescending(File.GetLastWriteTimeUtc).ToList();
        if (paths.Count == 0) return null;
        var picker = new Window { Title = "保存した作業を開く", Width = 520, Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var list = new ListBox { SelectedIndex = -1, ItemsSource = paths.Select(file => {
            var name = Path.GetFileNameWithoutExtension(file);
            if (file == legacy) name = "以前のバージョンの作業";
            else if (name.Length > 21 && name[^21] == '-') name = name[..^21];
            return $"{name}    {File.GetLastWriteTime(file):yyyy/MM/dd HH:mm}";
        }).ToArray() };
        list.SelectedIndex = 0;
        var open = PreviewAction("開く", true);
        var cancel = PreviewAction("キャンセル");
        var buttons = PreviewRow();
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0,10,0,0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(open);
        DockPanel.SetDock(buttons, Dock.Bottom);
        picker.Content = new DockPanel { Margin = new Thickness(16), Children = { buttons, list } };
        void Select() { if (list.SelectedIndex >= 0) picker.Close(paths[list.SelectedIndex]); }
        open.Click += (_, _) => Select();
        list.DoubleTapped += (_, _) => Select();
        cancel.Click += (_, _) => picker.Close();
        return await picker.ShowDialog<string?>(owner);
    }
}
