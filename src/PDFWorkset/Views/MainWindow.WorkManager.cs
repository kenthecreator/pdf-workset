using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    private sealed record SavedItem(string FileName, bool Removed, string Label);
    private static IEnumerable<SavedItem> SavedItems(string root, bool removed)
    {
        var folder = removed ? Path.Combine(root, "Deleted") : root;
        if (!Directory.Exists(folder)) yield break;
        var paths = removed
            ? Directory.EnumerateFiles(folder).Where(p => Path.GetFileName(p).Length > 33 &&
                Path.GetFileName(p)[32] == '-' && Guid.TryParseExact(Path.GetFileName(p)[..32], "N", out _))
            : new[] { Path.Combine(folder, "Workspace-v6.json"), Path.Combine(folder, "Single-v6.json") }
                .Where(File.Exists).Concat(Directory.Exists(Path.Combine(folder, "Drafts"))
                    ? Directory.EnumerateFiles(Path.Combine(folder, "Drafts"), "*.pwdraft") : Array.Empty<string>());
        foreach (var file in paths.Select(p => new FileInfo(p)).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var name = removed ? file.Name[33..] : file.Name;
            var display = Path.GetFileNameWithoutExtension(name);
            if (display.Length > 21 && display[^21] == '-' && display[^20..].All(Uri.IsHexDigit))
                display = display[..^21] + "  (" + display[^6..] + ")";
            var title = name switch {
                "Workspace-v6.json" => "通常版  ·  保存した作業",
                "Single-v6.json" => "プレビュー版  ·  旧形式",
                _ when name.EndsWith(".pwdraft", StringComparison.OrdinalIgnoreCase)
                    => "プレビュー版  ·  " + display,
                _ => null
            };
            if (title == null || file.LinkTarget != null) continue;
            var size = file.Length >= 1048576 ? $"{file.Length/1048576d:0.##} MB" : $"{Math.Max(1, Math.Ceiling(file.Length/1024d))} KB";
            yield return new SavedItem(file.FullName, removed, $"{title}\n{file.LastWriteTime:yyyy/MM/dd HH:mm}   ·   {size}");
        }
    }

    private static string MoveSavedItem(string root, SavedItem item)
    {
        var name = Path.GetFileName(item.FileName);
        if (item.Removed) name = name[33..];
        var folder = item.Removed ? (name.EndsWith(".pwdraft", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(root, "Drafts") : root) : Path.Combine(root, "Deleted");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, item.Removed ? name : $"{Guid.NewGuid():N}-{name}");
        if (File.Exists(target)) throw new IOException("同名の作業があります。現在の作業を上書きせず、復元を中止しました。");
        // Do not migrate a legacy copy back into the active list after user deletion.
        if (!item.Removed)
        {
            var marker = item.FileName + ".migrated";
            if (!File.Exists(marker) && (name.EndsWith(".json") || OperatingSystem.IsMacOS()))
                File.WriteAllText(marker, "");
        }
        File.Move(item.FileName, target);
        return target;
    }

    private async void OnManageWork(object? sender, RoutedEventArgs e)
    {
        if (_conversionCts == null && !_loadingWork) await ManageWorkAsync();
    }

    private async Task ManageWorkAsync(string? openArchive = null, Action<string>? replaceArchive = null)
    {
        var dialog = new Window { Title = "保存した作業を管理", Width = 610, Height = 430,
            MinWidth = 480, MinHeight = 310, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = PreviewBrush("AppBackgroundBrush"), Foreground = PreviewBrush("TextPrimaryBrush") };
        var tabs = new ComboBox { ItemsSource = new[] { "保存済み", "削除済み" }, SelectedIndex = 0, MinWidth = 150 };
        var list = new ListBox();
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,10) };
        var close = PreviewAction("閉じる");
        var move = PreviewAction("削除");
        var erase = PreviewAction("完全に削除");
        var row = PreviewRow(10);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.Children.Add(erase);
        row.Children.Add(move);
        row.Children.Add(close);
        var footer = new StackPanel { Children = { status, row } };
        var header = new StackPanel { Spacing = 8, Margin = new Thickness(0,0,0,10), Children = {
            tabs, new TextBlock { Text = "対象はこの端末で保存した作業です。元のPDFや画面上の編集内容は残ります。",
                TextWrapping = TextWrapping.Wrap } } };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(18), Children = { header, footer, list } };
        var items = new List<SavedItem>();
        bool Removed() => tabs.SelectedIndex == 1;
        void RefreshList()
        {
            list.SelectedIndex = -1;
            erase.IsVisible = Removed();
            move.Content = Removed() ? "復元" : "削除";
            ToolTip.SetTip(move, move.Content);
            Avalonia.Automation.AutomationProperties.SetName(move, (string)move.Content);
            move.IsEnabled = erase.IsEnabled = false;
            try
            {
                items = SavedItems(WorkFolder, Removed()).ToList();
                list.ItemsSource = items.Select(i => i.Label).ToArray();
                status.Text = Removed() ? $"削除済み {items.Count}件。完全に削除するまでは復元できます。"
                    : $"保存済み {items.Count}件。削除した作業は「削除済み」に移動します。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        list.SelectionChanged += (_, _) => move.IsEnabled = erase.IsEnabled = list.SelectedIndex >= 0;
        tabs.SelectionChanged += (_, _) => RefreshList();
        close.Click += (_, _) => dialog.Close();
        async Task Change(bool permanent)
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= items.Count) return;
            var item = items[list.SelectedIndex];
            if (permanent && !item.Removed) return;
            if (!item.Removed || permanent)
            {
                var confirm = new Window { Title = permanent ? "完全に削除" : "作業を削除", Width = 440,
                    SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var cancel = PreviewAction("キャンセル");
                var yes = PreviewAction(permanent ? "完全に削除" : "削除済みに移動", true);
                cancel.Click += (_, _) => confirm.Close(false);
                yes.Click += (_, _) => confirm.Close(true);
                confirm.Content = new StackPanel { Margin = new Thickness(20), Spacing = 14, Children = {
                    new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = permanent ? "完全に削除すると復元できません。" : "保存した作業を削除済みに移動しますか？" },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, yes } }
                } };
                if (!await confirm.ShowDialog<bool>(dialog)) return;
            }
            try
            {
                // A resumed draft may be the only copy of the active document.
                // Keep its backing data in the session until the editor closes.
                if (!item.Removed && (item.FileName == openArchive || item.FileName == _singleArchive))
                {
                    var scratch = NewTransferFile("active.pwdraft", archive: true);
                    File.Copy(item.FileName, scratch);
                    if (item.FileName == openArchive) replaceArchive?.Invoke(scratch);
                    if (item.FileName == _singleArchive)
                    {
                        _singleArchive = scratch;
                        _singleBaseline = null;
                    }
                }
                if (permanent) File.Delete(item.FileName);
                else MoveSavedItem(WorkFolder, item);
                if (item.FileName == SessionPath) _lastWork = null;
                RefreshList();
                status.Text = permanent ? "完全に削除しました。" : item.Removed ? "復元しました。" : "削除済みに移動しました。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        move.Click += async (_, _) => await Change(false);
        erase.Click += async (_, _) => await Change(true);
        RefreshList();
        await dialog.ShowDialog(this);
    }
}
