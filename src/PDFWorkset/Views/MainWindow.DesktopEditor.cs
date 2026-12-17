using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Styling;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PDFWorkset.Models;
using PDFWorkset.Services;
using System.Collections.ObjectModel;
using System.Text.Json;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    private sealed record SingleWork(string Source, long Modified, int[] Order, Dictionary<int,int> Angles,
        List<PdfTextEditDraft> Text, List<PdfShapeEditDraft> Shapes, OutputProperties Properties, int Index);
    // The preview hosts the same vector canvas and inspector as the normal editor.
    private sealed class PageSession(Action checkpoint, Action undo, Action done)
    {
        public readonly Grid Host = new() { ClipToBounds = true, Margin = new Thickness(8,0,0,0) };
        public Action Checkpoint { get; } = checkpoint;
        public Action Undo { get; } = undo;
        public Action Done { get; } = done;
        public Action<PreviewTextLayer, PdfPagePreviewItem>? LoadText;
        public Action<Image, PdfPagePreviewItem>? ConfigureImage;
        public Action? Commit;
        public Action<bool>? Inspect;
        public Action<int>? Rotate;
        public Action<double>? Zoom;
        public readonly Grid Stage = new() { ClipToBounds = true };
        public readonly Grid Inspector = new() { IsVisible = false, Width = 266, Margin = new Thickness(6,0,0,0) };
        public int Page;
        public bool Expanded;
    }

    private SingleWork? _singleWork;
    private string? _singleArchive;
    private string? _singleBaseline;
    private bool _showingSingle;
    private bool _confirmingHomeExit;
    private bool HasPendingPreview => _singleWork is { } work &&
        JsonSerializer.Serialize(work with { Index = 0 }) != _singleBaseline;

    private async Task ConfirmHomeExitAsync()
    {
        try
        {
            if (_windowClosed || !IsVisible) return;
            var dialog = new Window { Title = "未保存の変更があります", SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var edit = PreviewAction("編集に戻る");
            var discard = PreviewAction("変更を破棄して終了");
            edit.Click += (_, _) => dialog.Close(1);
            discard.Click += (_, _) => dialog.Close(2);
            dialog.Content = new StackPanel { Margin = new Thickness(16), Spacing = 10, Children = {
                new TextBlock { Text = "プレビューに未保存の変更があります。" }, edit, discard } };
            var choice = await dialog.ShowDialog<int>(this);
            if (choice == 1) ShowEditor(null);
            if (choice == 2)
            {
                _singleWork = null;
                Close();
            }
        }
        finally { _confirmingHomeExit = false; }
    }

    // Suppress the normal screen during a Windows file-association launch.
    internal void PrepareDirectPreview()
    {
        Title = AppIdentity.WindowTitle + " Preview";
        if (Content is Control normal) normal.IsVisible = false;
    }

    internal async Task OpenDirectPreviewAsync(string path)
    {
        var normal = Content as Control;
        try { await OpenDesktopEditorAsync(path); }
        finally
        {
            if (!_windowClosed) Title = AppIdentity.WindowTitle;
            if (normal != null) normal.IsVisible = true;
        }
    }

    private IBrush PreviewBrush(string key) => (IBrush)Resources[key]!;

    private Border PreviewCard(Control child) => new Border {
        Classes = { "glass-surface" }, Background = PreviewBrush("GlassPanelBrush"),
        BorderBrush = PreviewBrush("PanelBorderBrush"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(18), Padding = new Thickness(4),
        ClipToBounds = true, Child = child
    };

    private async Task OpenDesktopEditorAsync(string? path, string? verificationImage = null)
    {
        if (_showingSingle || _conversionCts != null || _windowClosed) return;
        if (path != null && HasPendingPreview)
        {
            await ShowMessageAsync("PDF編集", "先にプレビューの未保存の変更を保存または破棄してください。");
            return;
        }
        _showingSingle = true;
        try
        {
            // End each session before creating the next so disposed page controls can be collected.
            var next = await RunPreviewSessionAsync(path, verificationImage);
            while (next.Path != null && !_windowClosed)
            {
                var previous = (_singleWork, _singleArchive, _singleBaseline);
                _singleWork = next.Draft;
                _singleArchive = next.Archive;
                _singleBaseline = null;
                next = await RunPreviewSessionAsync(next.Draft == null ? next.Path : null, verificationImage);
                if (!next.Opened) (_singleWork, _singleArchive, _singleBaseline) = previous;
            }
        }
        finally { _showingSingle = false; }
    }

    private async Task<(bool Opened, string? Path, SingleWork? Draft, string? Archive)> RunPreviewSessionAsync(
        string? path, string? verificationImage)
    {
        StandardTransfer? transfer = null;
        string? transferPassword = null;
        string? nextPath = null;
        SingleWork? nextDraft = null;
        string? nextArchive = null;
        DirectoryInfo? unpacked = null;
        List<PdfPagePreviewItem>? pages = null;
        var renders = new HashSet<Task>();
        var normalContent = Content;
        var normalControl = normalContent as Control;
        if (normalControl != null) normalControl.IsEnabled = false;
        var normalTitle = Title;
        var normalBackground = Background;
        bool exitRequested = false;
        bool previewAttached = false;
        EventHandler<WindowClosingEventArgs>? previewClosing = null;
        EventHandler<KeyEventArgs>? previewKeys = null;
        EventHandler<SizeChangedEventArgs>? previewSizing = null;
        try
        {
            var draftFolder = Path.Combine(verificationImage == null ? WorkFolder : Path.GetDirectoryName(verificationImage)!, "Drafts");
            var legacy = Path.Combine(WorkFolder, "Single-v6.json");
            var archive = path == null ? _singleArchive : null;
            var state = path == null ? _singleWork : null;
            var empty = path == null && state == null;
            var passwords = new Dictionary<string,string>();
            long modified = 0;
            pages = new();
            if (!empty)
            {
                if (archive != null)
                {
                    unpacked = Directory.CreateTempSubdirectory("PDFWorkset-Draft-");
                    path = Path.Combine(unpacked.FullName, "source.pdf");
                    var original = await Task.Run(() => ReadPreviewDraft(archive, path));
                    if (state == null || original.Source != state.Source || original.Modified != state.Modified)
                        throw new InvalidDataException("保存した作業の内容が変更されています。");
                }
                else path = Path.GetFullPath(path ?? state!.Source);
                if (!File.Exists(path)) throw new FileNotFoundException("元のPDFが見つかりません。", path);
                modified = File.GetLastWriteTimeUtc(path).Ticks;
                if (archive == null && state != null && (state.Source != path || state.Modified != modified))
                    throw new InvalidDataException("元のPDFが変更されています。");
                if (RequiresPdfPassword(path))
                {
                    var password = await PromptForPdfPasswordAsync(path);
                    if (password == null) return default;
                    passwords[path] = password;
                }
                pages = await Task.Run(() => CreatePdfPagePreviews(new[] { path }, passwords, false, "", default));
                if (pages.Count == 0) throw new InvalidDataException("ページを表示できません。");
            }
            path ??= "";
            state ??= new SingleWork(path, modified, Enumerable.Range(1, pages.Count).ToArray(),
                new(), new(), new(), new(), 0);
            var baseline = !empty && ReferenceEquals(state, _singleWork) ? _singleBaseline : null;
            baseline ??= JsonSerializer.Serialize(state with { Index = 0 });
            var order = new ObservableCollection<PdfPagePreviewItem>(state.Order.Select(i => pages[i - 1]));
            if (_windowClosed) return default;
            var window = this;
            var previewTitle = empty ? AppIdentity.WindowTitle + " Preview" : $"{Path.GetFileName(state.Source)} — {AppIdentity.WindowTitle}";
            var previewBackground = PreviewBrush("AppBackgroundBrush");
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var notice = new TextBlock { Foreground = PreviewBrush("TextMutedBrush"), FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis };
            notice.PropertyChanged += (_, change) => {
                if (change.Property == TextBlock.TextProperty) ToolTip.SetTip(notice, notice.Text);
            };
            var list = new ListBox { ItemsSource = order, SelectionMode = SelectionMode.Multiple,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                ItemTemplate = new FuncDataTemplate<PdfPagePreviewItem>((item, _) =>
                    item is null ? null : new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4, Margin = new Thickness(0,5), Children = {
                        new Image { Source = item.Thumbnail, Height = 74, Width = 76, Stretch = Stretch.Uniform,
                            RenderTransform = new RotateTransform(state.Angles.GetValueOrDefault(item.PageNumber)),
                            HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = (order.IndexOf(item)+1).ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center }
                    } }) };
            var rowStyle = new Style(x => x.OfType<ListBoxItem>());
            rowStyle.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
                new FuncControlTemplate<ListBoxItem>((row, scope) => {
                    var presenter = new ContentPresenter { Name = "PART_ContentPresenter",
                        HorizontalContentAlignment = HorizontalAlignment.Center, Foreground = PreviewBrush("TextPrimaryBrush"),
                        Margin = new Thickness(4,2), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
                    scope.Register("PART_ContentPresenter", presenter);
                    presenter.Bind(ContentPresenter.ContentProperty, new TemplateBinding(ContentControl.ContentProperty), BindingPriority.Template);
                    presenter.Bind(ContentPresenter.ContentTemplateProperty, new TemplateBinding(ContentControl.ContentTemplateProperty), BindingPriority.Template);
                    void Highlight()
                    {
                        presenter.Background = row.IsSelected ? PreviewBrush("PreviewSelectionBrush") : Brushes.Transparent;
                        presenter.BorderBrush = row.IsSelected ? PreviewBrush("PreviewSelectionBorderBrush") : Brushes.Transparent;
                    }
                    Highlight();
                    row.PropertyChanged += (_, e) => { if (e.Property == ListBoxItem.IsSelectedProperty) Highlight(); };
                    return presenter;
                })));
            list.Styles.Add(rowStyle);
            var edit = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var rotate = PreviewRow();
            var pageActions = PreviewRow();
            pageActions.HorizontalAlignment = HorizontalAlignment.Center;
            var convert = PreviewRow();
            var recognize = PreviewRow();
            var commands = PreviewRow(10);
            var navigation = PreviewRow();
            var counter = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            var conversionGroup = PreviewCard(convert);
            var ocrGroup = PreviewCard(recognize);
            var bar = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0,14,0,0), Children = { edit, conversionGroup, ocrGroup } };
            var modes = PreviewRow(2);
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = {
                    new Image { Source = Required<Image>("AppHeaderIcon").Source, Width = 27, Height = 27, Stretch = Stretch.Uniform },
                    new TextBlock { Text = "PDF Workset", FontWeight = FontWeight.Bold, FontSize = 18 },
                    new TextBlock { Text = "Preview", FontWeight = FontWeight.Normal, FontSize = 18 },
                    new TextBlock { Text = "v6.6", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = PreviewBrush("TextMutedBrush") }
                } };
            var titleRow = new DockPanel { Height = 52, Margin = new Thickness(8,0) };
            var home = PreviewAction("通常版");
            home.Classes.Add("preview-action");
            var theme = PreviewAction("◐");
            ToolTip.SetTip(theme, "ライト／ダーク");
            theme.Click += (_, _) => FinishThemeDrag(_isDarkTheme ? 1 : 2);
            var topActions = PreviewRow(10);
            var segments = PreviewCard(modes);
            segments.Background = PreviewBrush("GlassDarkPillBrush");
            var printActions = PreviewRow(10);
            topActions.Children.Add(printActions);
            topActions.Children.Add(segments);
            topActions.Children.Add(home);
            topActions.Children.Add(theme);
            DockPanel.SetDock(topActions, Dock.Right);
            titleRow.Children.Add(topActions);
            titleRow.Children.Add(brand);
            var documentRow = new DockPanel { Height = 44, Margin = new Thickness(8,0) };
            DockPanel.SetDock(commands, Dock.Right);
            documentRow.Children.Add(commands);
            documentRow.Children.Add(new StackPanel { Margin = new Thickness(0,0,8,0), VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = empty ? previewTitle : Path.GetFileName(state.Source), FontWeight = FontWeight.SemiBold,
                    FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis }, notice } });
            var footer = PreviewCard(navigation);
            footer.HorizontalAlignment = HorizontalAlignment.Center;
            footer.VerticalAlignment = VerticalAlignment.Bottom;
            footer.Margin = new Thickness(0,0,0,14);
            var heading = new TextBlock { Text = "ページ", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0,5,0,7) };
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(pageActions, Dock.Bottom);
            pageActions.Margin = new Thickness(0,7,0,5);
            Action<int[],int>? dropPages = null;
            var pageList = PreviewPageList(list, (rows, index) => dropPages?.Invoke(rows, index));
            var rail = PreviewCard(new DockPanel { Children = { heading, pageActions, pageList } });
            rail.Width = 130;
            rail.Background = PreviewBrush("GlassDarkPillBrush");
            var root = new DockPanel { Margin = new Thickness(6,0,6,6), Background = previewBackground };
            DockPanel.SetDock(titleRow, Dock.Top);
            root.Children.Add(titleRow);
            DockPanel.SetDock(documentRow, Dock.Top);
            root.Children.Add(documentRow);
            DockPanel.SetDock(rail, Dock.Left);
            root.Children.Add(rail);
            var placeholder = PreviewAction("PDFを開く");
            placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            placeholder.IsVisible = empty;
            bar.IsVisible = footer.IsVisible = !empty;
            var actions = new Dictionary<string,Button>();
            // Keep the native window and its current position, size and state.
            // Scale the preview down only when the available client area is small.
            var viewport = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = root };
            void FitPreview()
            {
                root.Width = Math.Max(820, ClientSize.Width - 12);
                root.Height = Math.Max(560, ClientSize.Height - 6);
            }
            previewSizing = (_, _) => FitPreview();
            var undo = new Stack<string>();
            var redo = new Stack<string>();
            PageSession session = null!;
            void Inspect(bool show)
            {
                session.Expanded = show;
                session.Inspect?.Invoke(show);
            }
            session = new PageSession(Checkpoint, () => Restore(undo, redo), () => Inspect(false));
            session.LoadText = async (layer, item) =>
            {
                var load = layer.LoadAsync(item, passwords.GetValueOrDefault(path));
                renders.Add(load);
                try { await load; }
                finally { renders.Remove(load); }
            };
            session.ConfigureImage = (image, item) => EnableDetailedPreview(image, window, item, passwords.GetValueOrDefault(path), modified, renders);
            DockPanel.SetDock(session.Inspector, Dock.Right);
            root.Children.Add(session.Inspector);
            session.Stage.Children.Add(session.Host);
            session.Stage.Children.Add(bar);
            session.Stage.Children.Add(footer);
            session.Stage.Children.Add(placeholder);
            root.Children.Add(session.Stage);
            void UpdateAvailability()
            {
                var rows = Selected();
                rail.IsVisible = order.Count > 1;
                actions["元に戻す"].IsEnabled = undo.Count > 0;
                actions["やり直す"].IsEnabled = redo.Count > 0;
                actions["前のページ"].IsEnabled = list.SelectedIndex > 0;
                actions["次のページ"].IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex + 1 < order.Count;
                actions["↑"].IsEnabled = rows.Length > 0 && rows[0] > 0;
                actions["↓"].IsEnabled = rows.Length > 0 && rows[^1] < order.Count - 1;
                actions["ページを削除"].IsEnabled = rows.Length > 0 && rows.Length < order.Count;
                actions["作業を開く"].IsEnabled = true;
                foreach (var key in new[] { "作業を保存", "別名で保存", "文書情報", "印刷", "印刷プレビュー" }) actions[key].IsEnabled = !empty;
            }
            SingleWork Snapshot()
            {
                session.Commit?.Invoke();
                return state with { Index = Math.Max(0, list.SelectedIndex), Order = order.Select(p => p.PageNumber).ToArray() };
            }
            int[] Selected() => list.Selection.SelectedIndexes.OrderBy(i => i).ToArray();
            void Refresh()
            {
                if (list.SelectedItem is not PdfPagePreviewItem item) return;
                if (session.Page != item.PageNumber)
                {
                    session.Commit?.Invoke();
                    session.Page = item.PageNumber;
                    session.Host.Children.Clear();
                    session.Inspector.Children.Clear();
                    // Embedded setup has no modal wait. Changes are committed before every page transition.
                    OpenSimpleEditWindowAsync(item, window, state.Text, state.Shapes, session).GetAwaiter().GetResult();
                }
                session.Rotate?.Invoke(state.Angles.GetValueOrDefault(item.PageNumber));
                foreach (var row in list.GetVisualDescendants().OfType<ListBoxItem>())
                {
                    if (row.DataContext is not PdfPagePreviewItem page) continue;
                    var index = order.IndexOf(page);
                    if (index < 0) continue;
                    if (row.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault() is { } number)
                        number.Text = (index + 1).ToString();
                    if (row.GetVisualDescendants().OfType<Image>().FirstOrDefault() is { } thumbnail)
                        thumbnail.RenderTransform = new RotateTransform(state.Angles.GetValueOrDefault(page.PageNumber));
                }
                counter.Text = $"{list.SelectedIndex + 1} / {order.Count}" +
                    (list.Selection.Count > 1 ? $" · {list.Selection.Count}ページ選択中" : "");
                UpdateAvailability();
            }
            void Restore(Stack<string> from, Stack<string> to)
            {
                if (from.Count == 0) return;
                to.Push(JsonSerializer.Serialize(Snapshot()));
                session.Commit = null;
                session.Page = 0;
                state = JsonSerializer.Deserialize<SingleWork>(from.Pop())!;
                notice.Text = "";
                order.Clear();
                foreach (var n in state.Order) order.Add(pages[n-1]);
                list.SelectedIndex = state.Index;
                Refresh();
            }
            void Checkpoint()
            {
                undo.Push(JsonSerializer.Serialize(Snapshot()));
                redo.Clear();
                UpdateAvailability();
            }
            bool busy = false;
            bool prompting = false, discard = false;
            string CurrentEdits() => JsonSerializer.Serialize(Snapshot() with { Index = 0 });
            async Task SaveDraft()
            {
                if (passwords.Count > 0) throw new InvalidOperationException("暗号化されたPDFは作業を保存できません。");
                var snapshot = Snapshot();
                busy = true;
                root.IsEnabled = false;
                try
                {
                    var saved = await Task.Run(() => WritePreviewDraft(draftFolder, path, modified, snapshot));
                    archive = saved;
                    baseline = JsonSerializer.Serialize(snapshot with { Index = 0 });
                    notice.Text = "作業を保存済み";
                }
                finally { busy = false; root.IsEnabled = true; }
            }
            async Task<bool> ConfirmDiscard()
            {
                if (empty || CurrentEdits() == baseline) return true;
                var confirm = new Window { Title = "未保存の変更があります", SizeToContent = SizeToContent.WidthAndHeight,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var cancel = PreviewAction("編集に戻る");
                var proceed = PreviewAction("変更を破棄");
                var save = PreviewAction("作業を保存", true);
                save.IsVisible = passwords.Count == 0;
                cancel.Click += (_, _) => confirm.Close(0);
                proceed.Click += (_, _) => confirm.Close(1);
                save.Click += (_, _) => confirm.Close(2);
                confirm.Content = new StackPanel { Margin = new Thickness(20), Spacing = 14, Children = {
                    new TextBlock { Text = "未保存の変更があります。作業を保存しますか？" },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, proceed, save } }
                } };
                var choice = await confirm.ShowDialog<int>(window);
                if (choice == 2) await SaveDraft();
                return choice != 0;
            }
            previewClosing = (_, e) => {
                e.Cancel = true;
                if (busy || prompting) return;
                prompting = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(async () => {
                    try
                    {
                        if (!await ConfirmDiscard()) return;
                        discard = exitRequested = true;
                        finished.TrySetResult(true);
                    }
                    catch (Exception ex) { notice.Text = FriendlyErrorFormatter.ToUserMessage(ex); }
                    finally { prompting = false; }
                });
            };
            Panel group = edit;
            void Add(string name, Func<Task> action)
            {
                var button = PreviewAction(name, name == "別名で保存",
                    group == navigation || group == rotate || group == recognize || group == convert);
                actions.Add(name, button);
                button.Classes.Add("preview-action");
                button.Click += async (_, _) =>
                {
                    if (busy || prompting || finished.Task.IsCompleted) return;
                    busy = true;
                    try { await action(); }
                    catch (Exception ex) { Program.TraceGuiVerification(ex.ToString()); notice.Text = FriendlyErrorFormatter.ToUserMessage(ex); }
                    finally { root.IsEnabled = true; busy = false; UpdateAvailability(); }
                };
                group.Children.Add(button);
            }
            void Simple(string name, Action action) => Add(name, () => { action(); return Task.CompletedTask; });
            dropPages = (rows, index) => {
                if (busy || rows.Length == 0 || rows[^1] >= order.Count || index > order.Count) return;
                var first = index - rows.Count(i => i < index);
                if (rows.SequenceEqual(Enumerable.Range(first, rows.Length))) return;
                var moved = rows.Select(i => order[i]).ToArray();
                Checkpoint();
                list.Selection.Clear();
                foreach (var i in rows.Reverse()) order.RemoveAt(i);
                for (int i = 0; i < moved.Length; i++) order.Insert(first+i, moved[i]);
                list.Selection.SelectRange(first, first + rows.Length - 1);
                list.ScrollIntoView(first);
                notice.Text = "ページ順を変更しました（未保存）";
            };
            void Move(int delta)
            {
                var rows = Selected();
                if (rows.Length == 0 || rows[0] + delta < 0 || rows[^1] + delta >= order.Count) return;
                Checkpoint();
                list.Selection.Clear();
                foreach (var i in delta < 0 ? rows : rows.Reverse())
                    order.Move(i, i + delta);
                foreach (var i in rows) list.Selection.Select(i + delta);
                notice.Text = "ページ順を変更しました（未保存）";
            }
            home.Click += async (_, _) => {
                if (busy || prompting || finished.Task.IsCompleted) return;
                busy = true;
                try
                {
                    if (!empty && await CanTransferAsync())
                    {
                        root.IsEnabled = false;
                        transfer = await PrepareStandardAsync(Snapshot(), path, modified, passwords, pages, unpacked != null);
                        transferPassword = passwords.GetValueOrDefault(path);
                    }
                    finished.TrySetResult(true);
                }
                catch (Exception ex) { await ShowMessageAsync("作業の引き継ぎ", ex.Message); }
                finally { busy = false; root.IsEnabled = true; }
            };
            group = commands;
            Simple("元に戻す", () => Restore(undo, redo));
            Simple("やり直す", () => Restore(redo, undo));
            group = edit;
            Simple("文字と図形", () => Inspect(!session.Expanded));
            group = pageActions;
            Simple("↑", () => Move(-1));
            Simple("↓", () => Move(1));
            Simple("ページを削除", () => {
                var rows = Selected();
                if (rows.Length == 0 || rows.Length == order.Count) return;
                Checkpoint();
                list.Selection.Clear();
                foreach (var i in rows.Reverse()) order.RemoveAt(i);
                list.SelectedIndex = Math.Min(rows[0], order.Count - 1);
            });
            void RotatePages(int delta) {
                var rows = Selected();
                if (rows.Length == 0) return;
                Checkpoint();
                foreach (var i in rows)
                {
                    var number = order[i].PageNumber;
                    state.Angles[number] = (state.Angles.GetValueOrDefault(number) + delta + 360) % 360;
                }
                Refresh();
            }
            group = rotate;
            var rotationGroup = PreviewCard(rotate);
            rotationGroup.Margin = new Thickness(8,0);
            edit.Children.Add(rotationGroup);
            Simple("左回転", () => RotatePages(-90));
            Simple("右回転", () => RotatePages(90));
            group = commands;
            async Task SwitchDocument(bool resume)
            {
                SingleWork? loaded = null;
                string? source;
                if (resume)
                {
                    var chosen = await PickPreviewDraft(window, draftFolder, legacy);
                    if (chosen == null)
                    {
                        if (!File.Exists(legacy) && (!Directory.Exists(draftFolder) || !Directory.EnumerateFiles(draftFolder, "*.pwdraft").Any())) notice.Text = "保存された作業がありません。";
                        return;
                    }
                    if (chosen == legacy)
                    {
                        loaded = JsonSerializer.Deserialize<SingleWork>(await File.ReadAllTextAsync(legacy)) ?? throw new InvalidDataException();
                        if (File.GetLastWriteTimeUtc(loaded.Source).Ticks != loaded.Modified)
                            throw new IOException("元のPDFが変更されているか、見つかりません。");
                    }
                    if (!await ConfirmDiscard()) return;
                    if (chosen != legacy) loaded = await Task.Run(() => ReadPreviewDraft(chosen));
                    source = loaded!.Source;
                    if (chosen != legacy) nextArchive = chosen;
                }
                else
                {
                    var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                        Title = "PDFを開く", FileTypeFilter = new[] { FilePickerFileTypes.Pdf } });
                    source = files.FirstOrDefault()?.TryGetLocalPath();
                    if (source == null) return;
                }
                if (!resume && !await ConfirmDiscard()) return;
                nextPath = source;
                nextDraft = loaded;
                finished.TrySetResult(true);
            }
            placeholder.Click += (_, _) => actions["開く"].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Add("開く", () => SwitchDocument(false));
            Add("文書情報", async () => {
                if (await EditPropertiesAsync(window, state.Properties) is { } value)
                {
                    Checkpoint();
                    state = state with { Properties = value };
                }
            });
            Add("作業を保存", SaveDraft);
            async Task Export(bool single)
            {
                var rows = Selected();
                if (single && rows.Length == 0) return;
                var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                    SuggestedStartLocation = await GetOutputPickerLocationAsync(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                    Title = single ? "選択ページのみ出力" : "別名で保存", DefaultExtension = "pdf", FileTypeChoices = new[] { FilePickerFileTypes.Pdf },
                    SuggestedFileName = Path.GetFileNameWithoutExtension(state.Source) + (single ? "-page.pdf" : "-edited.pdf") });
                if (file?.TryGetLocalPath() is not { } destination) return;
                if (File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("元のPDFが変更されています。");
                busy = true;
                root.IsEnabled = false;
                session.Commit?.Invoke();
                var request = MakeEditRequest(new[] { path }, destination, passwords, state.Text, state.Shapes)
                    with { PageOrder = single ? rows.Select(i => order[i].PageNumber).ToArray() : Snapshot().Order, Rotations = state.Angles };
                OutputProperties.Current.Value = state.Properties;
                var result = await _pdfDocumentService.SimpleEditAsync(request, new Progress<ConversionProgress>(), default);
                if (!single) baseline = CurrentEdits();
                notice.Text = "保存しました  " + result.OutputPaths.Single();
            }
            group = edit;
            Add("選択ページのみ出力", () => Export(true));
            group = commands;
            Add("作業を開く", () => SwitchDocument(true));
            Add("別名で保存", () => Export(false));
            var printLabel = new TextBlock { Foreground = PreviewBrush("TextPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, FontSize = 14 };
            var printBar = new ProgressBar { Height = 8, Margin = new Thickness(0, 14, 0, 0) };
            var printCard = new Border {
                IsVisible = false, Background = previewBackground, BorderBrush = PreviewBrush("PanelBorderBrush"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(24),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { Width = 310, Children = { printLabel, printBar } }
            };
            async Task Print(bool preview)
            {
                if (empty) return;
                if (File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("元のPDFが変更されています。");
                busy = true;
                session.Commit?.Invoke();
                root.IsEnabled = false;
                var directory = Directory.CreateTempSubdirectory("PDFWorkset-Print-");
                bool active = true;
                void Progress(int done, int total)
                {
                    if (!active) return;
                    printLabel.Text = total == 0 ? "印刷用のPDFを準備しています…" :
                        done == total ? "印刷キューへの送信を確定中…" :
                        $"印刷データを送信中　{done} / {total} ページ（{100 * done / total}%）";
                    printBar.IsIndeterminate = done == total;
                    printBar.Maximum = Math.Max(1, total);
                    printBar.Value = done;
                    printCard.IsVisible = true;
                }
                try
                {
                    var request = MakeEditRequest(new[] { path }, Path.Combine(directory.FullName, "proof.pdf"),
                        passwords, state.Text, state.Shapes) with { PageOrder = Snapshot().Order, Rotations = state.Angles };
                    Progress(0, 0);
                    await Task.Run(() => WindowsPrinting.CheckPermissions(path, passwords.GetValueOrDefault(path)));
                    OutputProperties.Current.Value = state.Properties;
                    var result = await _pdfDocumentService.SimpleEditAsync(request, new Progress<ConversionProgress>(), default);
                    var proof = result.OutputPaths.Single();
                    printCard.IsVisible = false;
                    var action = preview ? await ShowPrintPreview(window, proof, order.Count) : PrintChoice.Print;
                    if (action == PrintChoice.Save) await Export(false);
                    if (action == PrintChoice.Print)
                        notice.Text = await WindowsPrinting.PrintAsync(window, proof, Path.GetFileName(state.Source), order.Count, Progress)
                            ? "印刷キューに送信しました。" : "印刷をキャンセルしました。";
                }
                finally
                {
                    active = false;
                    printCard.IsVisible = false;
                    directory.Delete(true);
                }
            }
            group = printActions;
            Add("作業管理", () => ManageWorkAsync(archive, replacement => {
                archive = replacement;
                baseline = "";
                notice.Text = "作業は未保存です。";
            }));
            Add("印刷プレビュー", () => Print(true));
            Add("印刷", () => Print(false));
            group = navigation;
            void Navigate(int step)
            {
                var next = list.SelectedIndex + step;
                if (next < 0 || next >= order.Count) return;
                list.Selection.Clear();
                list.SelectedIndex = next;
                list.ScrollIntoView(next);
            }
            Simple("前のページ", () => Navigate(-1));
            navigation.Children.Add(counter);
            Simple("次のページ", () => Navigate(1));
            Simple("縮小", () => session.Zoom?.Invoke(-0.2));
            Simple("ページ全体", () => session.Zoom?.Invoke(0));
            Simple("拡大", () => session.Zoom?.Invoke(0.2));

            ComboBox Choice(string label, params string[] options)
            {
                var box = new ComboBox { ItemsSource = options, SelectedIndex = 0, Margin = new Thickness(2,0),
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 12,
                    Padding = new Thickness(6,1), Height = 28, MinHeight = 28, Foreground = PreviewBrush("TextPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(box, label);
                group.Children.Add(box);
                return box;
            }
            group = convert;
            var format = Choice("画像形式", "PNG", "JPEG");
            var quality = Choice("画質", "普通（200 dpi）", "高画質（300 dpi）", "超高画質（600 dpi）");
            quality.SelectedIndex = 1;
            group = recognize;
            var language = Choice("PDFの言語", "日本語・英語", "日本語", "英語");
            Add("このページを文字認識", () => ProcessPage(true));
            group = convert;
            Add("このページを画像に保存", () => ProcessPage(false));
            async Task ProcessPage(bool ocr)
            {
                if (list.SelectedItem is not PdfPagePreviewItem item) return;
                int dpi = ocr ? 300 : new[] { 200, 300, 600 }[quality.SelectedIndex];
                var width = item.PageWidthPoints * dpi / 72;
                var height = item.PageHeightPoints * dpi / 72;
                if (width is < 1 or > 32768 || height is < 1 or > 32768 || width * height > 80_000_000)
                    throw new InvalidOperationException("画像が大きすぎます。画質を下げてください。");
                var png = format.SelectedIndex == 0;
                var extension = png ? "png" : "jpg";
                string? destination = verificationImage;
                if (!ocr && destination == null)
                {
                    var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                        SuggestedStartLocation = await GetOutputPickerLocationAsync(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                        Title = "このページを画像に保存", DefaultExtension = extension,
                        FileTypeChoices = new[] { new FilePickerFileType(png ? "PNG" : "JPEG") { Patterns = new[] { "*." + extension } } },
                        SuggestedFileName = $"{Path.GetFileNameWithoutExtension(state.Source)}-{list.SelectedIndex + 1}.{extension}" });
                    destination = file?.TryGetLocalPath();
                    if (destination == null) return;
                    destination = Path.ChangeExtension(destination, extension);
                }
                if (File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("元のPDFが変更されています。");
                session.Commit?.Invoke();
                busy = true;
                root.IsEnabled = false;
                notice.Text = ocr ? "認識中…" : "画像を保存しています…";
                if (ocr) actions["このページを文字認識"].Content = "認識中…";
                var directory = Directory.CreateTempSubdirectory("PDFWorkset-Preview-");
                try
                {
                    var progress = new Progress<ConversionProgress>();
                    var request = MakeEditRequest(new[] { path }, Path.Combine(directory.FullName, "page.pdf"), passwords, state.Text, state.Shapes)
                        with { PageOrder = new[] { item.PageNumber }, Rotations = state.Angles };
                    var pdf = (await _pdfDocumentService.SimpleEditAsync(request, progress, default)).OutputPaths.Single();
                    if (ocr)
                    {
                        var output = Path.Combine(directory.FullName, "result.txt");
                        var lang = new[] { "jpn+eng", "jpn", "eng" }[language.SelectedIndex];
                        await new OfflineOcrService().ExtractBundledAsync(pdf, output, lang, "1", "", progress, default);
                        var lines = await File.ReadAllLinesAsync(output);
                        await ShowPreviewText(window, $"{Path.GetFileName(state.Source)} · {list.SelectedIndex + 1}ページ",
                            string.Join(Environment.NewLine, lines.Skip(1)).Trim());
                        notice.Text = "文字認識が完了しました";
                    }
                    else
                    {
                        var image = new PdfToImageRequest(new[] { pdf }, directory.FullName, "preview",
                            png ? PdfImageFormat.Png : PdfImageFormat.Jpeg, dpi, "1", new Dictionary<string,string>());
                        var result = await _pdfToImageService.ConvertAsync(image, progress, default);
                        if (result.HasErrors) throw new IOException(string.Join(Environment.NewLine, result.Errors));
                        var source = Directory.GetFiles(directory.FullName, "*." + extension).Single();
                        var saved = await Task.Run(() => AtomicFile.Write(destination!, temp => File.Copy(source, temp)));
                        notice.Text = "保存しました  " + Path.GetFileName(saved);
                    }
                }
                finally
                {
                    if (ocr) actions["このページを文字認識"].Content = "このページを文字認識";
                    directory.Delete(true);
                }
            }
            var selectors = new[] { "PDF編集", "PDF変換", "OCR" }.Select(label => PreviewAction(label)).ToArray();
            void SelectMode(int index)
            {
                edit.IsVisible = index == 0;
                conversionGroup.IsVisible = index == 1;
                ocrGroup.IsVisible = index == 2;
                pageActions.IsVisible = index == 0;
                if (index != 0 && session.Expanded) Inspect(false);
                foreach (var button in commands.Children.OfType<Button>())
                    button.IsVisible = index == 0 || button.Tag as string is "作業を保存" or "開く" or "作業を開く";
                foreach (var selector in selectors)
                {
                    var active = selector == selectors[index];
                    selector.Background = active ? PreviewBrush("ModePillBrush") : Brushes.Transparent;
                    selector.BorderBrush = active ? PreviewBrush("ModePillBorderBrush") : Brushes.Transparent;
                    selector.FontWeight = active ? FontWeight.Bold : FontWeight.Normal;
                }
            }
            foreach (var selector in selectors)
            {
                selector.Classes.Add("preview-action");
                selector.Width = 84;
                selector.HorizontalContentAlignment = HorizontalAlignment.Center;
                selector.Click += (_, _) => SelectMode(Array.IndexOf(selectors, selector));
                modes.Children.Add(selector);
            }
            previewKeys = (_, e) => {
                if (busy || e.Handled) return;
                var command = (e.KeyModifiers, e.Key) switch
                {
                    (KeyModifiers.Control, Key.P) => "印刷",
                    (KeyModifiers.Control | KeyModifiers.Shift, Key.P) => "印刷プレビュー",
                    (KeyModifiers.Control, Key.O) => "開く",
                    (KeyModifiers.Control, Key.S) => "作業を保存",
                    (KeyModifiers.Control | KeyModifiers.Shift, Key.S) => "別名で保存",
                    (KeyModifiers.Control, Key.Z) => "元に戻す",
                    (KeyModifiers.Control, Key.Y) or (KeyModifiers.Control | KeyModifiers.Shift, Key.Z) => "やり直す",
                    _ => null
                };
                if (command == null || !actions[command].IsEffectivelyEnabled) return;
                e.Handled = true;
                actions[command].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            SelectMode(0);
            list.SelectionChanged += (_, _) => Refresh();
            UpdateAvailability();
            if (!empty) list.SelectedIndex = Math.Clamp(state.Index, 0, order.Count - 1);
            Refresh();
            window.Closing += previewClosing;
            window.KeyDown += previewKeys;
            window.SizeChanged += previewSizing;
            previewAttached = true;
            window.Title = previewTitle;
            window.Background = previewBackground;
            FitPreview();
            window.Content = new Grid { Children = { viewport, printCard } };
            await finished.Task;
            _singleWork = empty || discard ? null : Snapshot();
            _singleArchive = _singleWork == null ? null : archive;
            _singleBaseline = _singleWork == null ? null : baseline;
        }
        catch (Exception ex) { if (!_windowClosed) await ShowMessageAsync("PDF編集", FriendlyErrorFormatter.ToUserMessage(ex)); }
        finally
        {
            // Detach first to cancel queued work. A native PDFium render already in progress
            // must finish before releasing the PDF and shutting down the desktop lifetime.
            if (previewAttached && !_windowClosed) Content = exitRequested ? null : normalContent;
            if (renders.Count != 0) await Task.WhenAll(renders.ToArray());
            if (previewClosing != null) Closing -= previewClosing;
            if (previewKeys != null) KeyDown -= previewKeys;
            if (previewSizing != null) SizeChanged -= previewSizing;
            if (previewAttached && !_windowClosed && !exitRequested)
            {
                Title = normalTitle;
                Background = normalBackground;
            }
            if (normalControl != null) normalControl.IsEnabled = true;
            if (pages != null) DisposeOcrPages(pages);
            if (unpacked != null)
            {
                try { unpacked.Delete(true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Program.TraceGuiVerification(ex.Message); }
            }
        }
        if (transfer != null && !_windowClosed) ApplyTransfer(transfer, transferPassword);
        if (exitRequested && !_windowClosed)
        {
            Close();
        }
        return (previewAttached, nextPath, nextDraft, nextArchive);
    }

    private async Task ShowPreviewText(Window owner, string label, string text)
    {
        var result = new Window { Title = "認識結果", Width = 490, Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var close = PreviewAction("閉じる", true);
        close.Click += (_, _) => result.Close();
        var copy = PreviewAction("コピー");
        var found = text.Length != 0 && text != "[文字を認識できませんでした]";
        copy.IsVisible = found;
        copy.Click += async (_, _) => {
            try { if (result.Clipboard == null) return; await result.Clipboard.SetTextAsync(text); copy.Content = "コピーしました"; }
            catch (Exception) { copy.Content = "コピーできませんでした"; }
        };
        var buttons = PreviewRow();
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var heading = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0,0,0,10) };
        DockPanel.SetDock(heading, Dock.Top);
        result.Content = new DockPanel { Margin = new Thickness(16), Children = {
            heading, buttons, new TextBox { Text = found ? text : "文字が見つかりませんでした。", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0,0,0,10) }
        } };
        await result.ShowDialog(owner);
    }
}
