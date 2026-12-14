using Avalonia.Controls;
using Avalonia.Layout;
using PDFWorkset.Models;
using PDFWorkset.Services;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    private sealed record StandardTransfer(string Source, List<PdfTextEditDraft> Text,
        List<PdfShapeEditDraft> Shapes, OutputProperties Properties, int Index);

    [DllImport("libPDFWorksetEditor.dylib", EntryPoint = "pdfworkset_transfer")]
    private static extern int TransferEditor([MarshalAs(UnmanagedType.LPUTF8Str)] string folder);

    private (string File, int Page)? _transferFocus;
    private readonly HashSet<string> _transferFiles = new();
    private string NewTransferFile(string source, bool archive = false)
    {
        var name = Path.GetFileName(source);
        if (!name.EndsWith(archive ? ".pwdraft" : ".pdf", StringComparison.OrdinalIgnoreCase) || name.Contains(':')) throw new InvalidDataException("PDF名が不正です。");
        var file = Path.Combine(Directory.CreateTempSubdirectory("PDFWorkset-Edit-").FullName, name);
        _transferFiles.Add(file);
        return file;
    }

    private void ReleaseTransfers()
    {
        foreach (var file in _transferFiles)
        {
            try
            {
                var folder = Path.GetDirectoryName(file)!;
                File.Delete(file);
                File.Delete(Path.Combine(folder, "objects.json"));
                Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Program.TraceGuiVerification(ex.Message); }
        }
        _transferFiles.Clear();
    }

    private async Task<bool> CanTransferAsync()
    {
        if (_pdfFiles.Count == 0 && _pdfTextEdits.Count == 0 && _pdfShapeEdits.Count == 0) return true;
        var dialog = new Window { Title = "通常版に引き継ぐ", Width = 460, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var keep = PreviewAction("通常版の作業を残す");
        var replace = PreviewAction("入れ替えて編集", true);
        keep.Click += (_, _) => dialog.Close(false);
        replace.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 16, Children = {
            new TextBlock { Text = "通常版のPDF一覧と編集中の文字・図形を、プレビュー版の内容に入れ替えますか？ 通常版の未保存の変更は失われます。元のPDFと保存済みの作業は変更しません。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 10, Children = { keep, replace } }
        } };
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task ImportMacEditorAsync()
    {
        if (!await CanTransferAsync()) return;
        var file = NewTransferFile("source.pdf");
        var folder = Path.GetDirectoryName(file)!;
        if (TransferEditor(folder) != 1) throw new IOException("プレビューの内容を読み込めませんでした。");
        var json = Path.Combine(folder, "objects.json");
        var data = JsonSerializer.Deserialize<StandardTransfer>(File.ReadAllText(json)) ?? throw new InvalidDataException();
        File.Delete(json);
        var actual = Path.Combine(folder, Path.GetFileName(data.Source));
        if (!File.Exists(actual)) throw new FileNotFoundException("引き継ぎ用PDFがありません。");
        _transferFiles.Remove(file);
        _transferFiles.Add(actual);
        ApplyTransfer(data with { Source = actual }, null);
    }

    private async Task<StandardTransfer> PrepareStandardAsync(SingleWork work, string path, long modified,
        IReadOnlyDictionary<string,string> passwords, List<PdfPagePreviewItem> pages, bool archived)
    {
        if (File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("元のPDFが変更されています。");
        // A separate object graph keeps subsequent standard edits independent of Preview undo and drafts.
        var copy = JsonSerializer.Deserialize<SingleWork>(JsonSerializer.Serialize(work))!;
        var mapping = copy.Order.Select((number, i) => (number, next: i + 1)).ToDictionary(x => x.number, x => x.next);
        copy.Text.RemoveAll(x => !mapping.ContainsKey(x.PageNumber));
        copy.Shapes.RemoveAll(x => !mapping.ContainsKey(x.PageNumber));
        var structural = !copy.Order.SequenceEqual(Enumerable.Range(1, pages.Count)) ||
                         copy.Order.Any(n => copy.Angles.GetValueOrDefault(n) != 0);
        var source = path;
        if (structural)
        {
            var destination = NewTransferFile(work.Source);
            var request = MakeEditRequest(new[] { path }, destination, passwords, new(), new())
                with { PageOrder = copy.Order, Rotations = copy.Angles };
            OutputProperties.Current.Value = copy.Properties;
            source = (await _pdfDocumentService.SimpleEditAsync(request, new Progress<ConversionProgress>(), default)).OutputPaths.Single();
        }
        else if (archived)
        {
            source = NewTransferFile(work.Source);
            File.Copy(path, source);
        }

        (double X, double Y, double Angle) Pose(int n, double x, double y, double w, double h, double angle)
        {
            var page = pages[n-1];
            var turn = copy.Angles.GetValueOrDefault(n);
            var cx = x + w/2;
            var cy = y + h/2;
            (cx, cy) = turn switch {
                90 => (page.PageHeightPoints - cy, cx),
                180 => (page.PageWidthPoints - cx, page.PageHeightPoints - cy),
                270 => (cy, page.PageWidthPoints - cx),
                _ => (cx,cy)
            };
            return (cx - w/2, cy - h/2, angle + turn);
        }
        foreach (var item in copy.Text)
        {
            (item.X, item.Y, item.RotationDegrees) = Pose(item.PageNumber,item.X,item.Y,item.Width,item.Height,item.RotationDegrees);
            item.PageNumber = mapping[item.PageNumber];
        }
        foreach (var item in copy.Shapes)
        {
            (item.X, item.Y, item.RotationDegrees) = Pose(item.PageNumber,item.X,item.Y,item.Width,item.Height,item.RotationDegrees);
            item.PageNumber = mapping[item.PageNumber];
        }
        return new StandardTransfer(source, copy.Text, copy.Shapes, copy.Properties, copy.Index);
    }

    private void ApplyTransfer(StandardTransfer data, string? password)
    {
        _pdfFiles.Clear();
        _pdfPasswords.Clear();
        if (password != null) _pdfPasswords[data.Source] = password;
        _pdfTextEdits.Clear();
        _pdfTextEdits.AddRange(data.Text);
        _pdfShapeEdits.Clear();
        // The line editor stores two endpoints, unlike the centre + angle of other shapes.
        foreach (var line in data.Shapes.Where(x => x.ShapeType is "Line" or "HorizontalLine"))
        {
            var a = line.RotationDegrees * Math.PI / 180;
            var dx = line.Width * Math.Cos(a) - line.Height * Math.Sin(a);
            var dy = line.Width * Math.Sin(a) + line.Height * Math.Cos(a);
            line.X += (line.Width - dx) / 2;
            line.Y += (line.Height - dy) / 2;
            line.Width = dx;
            line.Height = dy;
            line.RotationDegrees = 0;
        }
        _pdfShapeEdits.AddRange(data.Shapes);
        _pdfFiles.Add(new FileItem(data.Source, _transferFiles.Contains(data.Source) ? "プレビューから引き継いだ作業用PDF" : null));
        _transferFocus = (data.Source, data.Index);
        ApplyProperties(ConversionMode.PdfTools, data.Properties);
        _pdfToolOperationCombo.SelectedIndex = 4;
        SetPdfPreviewDisplay(false);
        SetMode(ConversionMode.PdfTools);
        _pdfToolFilesList.SelectedIndex = 0;
        SetStatus($"プレビューから引き継ぎました（{data.Index+1}ページ目）。");
    }
}
