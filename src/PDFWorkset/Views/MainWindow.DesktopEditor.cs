using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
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
        public Action? Commit;
        public Action<bool>? Inspect;
        public Action<int>? Rotate;
        public Action<double>? Zoom;
        public int Page;
        public bool Expanded;
    }

    private SingleWork? _singleWork;
    private bool _showingSingle;

    private IBrush PreviewBrush(string key) => (IBrush)Resources[key]!;

    private Button PreviewAction(string name, bool primary = false)
    {
        var button = new Button {
            Content = name, Margin = new Thickness(3), Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(999), FontSize = 13,
            Background = PreviewBrush(primary ? "GlassAccentBrush" : "GlassButtonBrush"),
            BorderBrush = PreviewBrush(primary ? "AccentBorderBrush" : "ButtonBorderBrush"),
            BorderThickness = new Thickness(1),
            Foreground = PreviewBrush(primary ? "AccentTextBrush" : "TextPrimaryBrush")
        };
        if (primary) button.Classes.Add("start-glass");
        return button;
    }

    private Border PreviewCard(Control child) => new Border {
        Classes = { "glass-surface" }, Background = PreviewBrush("GlassPanelBrush"),
        BorderBrush = PreviewBrush("PanelBorderBrush"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(18), Padding = new Thickness(4),
        ClipToBounds = true, Child = child
    };

    private async Task OpenDesktopEditorAsync(string? path, string? verificationImage = null)
    {
        if (_showingSingle || _conversionCts != null) return;
        _showingSingle = true;
        string? nextPath = null;
        SingleWork? nextDraft = null;
        List<PdfPagePreviewItem>? pages = null;
        try
        {
            var draft = Path.Combine(WorkFolder, "Single-v6.json");
            var state = path == null ? _singleWork : null;
            if (path == null && state == null)
            {
                var picker = new Window { Icon = this.Icon, Title = "単一PDF編集", Width = 380, SizeToContent = SizeToContent.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner };
                picker.Background = PreviewBrush("AppBackgroundBrush");
                var open = PreviewAction("PDFを開く", true);
                var resume = PreviewAction("作業を開く");
                resume.IsEnabled = File.Exists(draft);
                open.Click += (_, _) => picker.Close(1);
                resume.Click += (_, _) => picker.Close(2);
                picker.Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24),
                    HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12, Children = { open, resume } };
                var choice = await picker.ShowDialog<int>(this);
                if (choice == 0) return;
                if (choice == 2)
                    state = JsonSerializer.Deserialize<SingleWork>(File.ReadAllText(draft)) ?? throw new InvalidDataException();
                else
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                        Title = "PDFを開く", FileTypeFilter = new[] { FilePickerFileTypes.Pdf } });
                    path = files.FirstOrDefault()?.TryGetLocalPath();
                    if (path == null) return;
                }
            }
            path = Path.GetFullPath(path ?? state!.Source);
            if (!File.Exists(path)) throw new FileNotFoundException("元のPDFが見つかりません。", path);
            var modified = File.GetLastWriteTimeUtc(path).Ticks;
            if (state != null && (state.Source != path || state.Modified != modified))
                throw new InvalidDataException("元のPDFが変更されています。");
            var passwords = new Dictionary<string,string>();
            if (RequiresPdfPassword(path))
            {
                var password = await PromptForPdfPasswordAsync(path);
                if (password == null) return;
                passwords[path] = password;
            }
            pages = await Task.Run(() => CreatePdfPagePreviews(new[] { path }, passwords, false, "", default));
            if (pages.Count == 0) throw new InvalidDataException("ページを表示できません。");
            state ??= new SingleWork(path, modified, Enumerable.Range(1, pages.Count).ToArray(),
                new(), new(), new(), new(), 0);
            var order = new ObservableCollection<PdfPagePreviewItem>(state.Order.Select(i => pages[i - 1]));
            var window = new Window { Icon = this.Icon, Title = $"{Path.GetFileName(path)} — {AppIdentity.WindowTitle}",
                Width = 1130, Height = 790, MinWidth = 780, MinHeight = 490, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            window.Background = PreviewBrush("AppBackgroundBrush");

            var notice = new TextBlock { Foreground = PreviewBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10) };
            var list = new ListBox { ItemsSource = order, Width = 130, SelectionMode = SelectionMode.Multiple,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ItemTemplate = new FuncDataTemplate<PdfPagePreviewItem>((item, _) =>
                    item is null ? null : new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4, Margin = new Thickness(0,5), Children = {
                        new Image { Source = item.Thumbnail, Height = 80, Width = 88, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = $"元の {item.PageNumber} ページ", HorizontalAlignment = HorizontalAlignment.Center }
                    } }) };
            var edit = new WrapPanel();
            var convert = new WrapPanel();
            var recognize = new WrapPanel();
            var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var navigation = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var counter = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0) };
            var bar = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { edit, convert, recognize } };
            var modes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = {
                    new Image { Source = Required<Image>("AppHeaderIcon").Source, Width = 27, Height = 27, Stretch = Stretch.Uniform },
                    new TextBlock { Text = "PDF Workset", FontWeight = FontWeight.Bold, FontSize = 18 },
                    new TextBlock { Text = "Preview", FontWeight = FontWeight.Normal, FontSize = 18 },
                    new TextBlock { Text = "v6.5", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = PreviewBrush("TextMutedBrush") }
                } };
            var titleRow = new DockPanel { Margin = new Thickness(8,2,8,8) };
            var home = PreviewAction("通常版");
            home.Classes.Add("preview-action");
            DockPanel.SetDock(home, Dock.Right);
            titleRow.Children.Add(home);
            DockPanel.SetDock(brand, Dock.Left);
            titleRow.Children.Add(brand);
            var theme = PreviewAction("◐");
            ToolTip.SetTip(theme, "ライト／ダーク");
            theme.Click += (_, _) => FinishThemeDrag(_isDarkTheme ? 1 : 2);
            DockPanel.SetDock(theme, Dock.Right);
            titleRow.Children.Insert(0, theme);
            titleRow.Children.Add(PreviewCard(modes));
            var documentRow = new DockPanel { Margin = new Thickness(6,0,6,6) };
            commands.MaxWidth = 690;
            DockPanel.SetDock(commands, Dock.Right);
            documentRow.Children.Add(commands);
            documentRow.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var footer = PreviewCard(navigation);
            footer.HorizontalAlignment = HorizontalAlignment.Center;
            footer.Margin = new Thickness(0,4);
            var tools = PreviewCard(bar);
            tools.Margin = new Thickness(0, 0, 0, 6);
            var rail = PreviewCard(list);
            var root = new DockPanel { Margin = new Thickness(8, 8, 8, 0) };
            DockPanel.SetDock(titleRow, Dock.Top);
            root.Children.Add(titleRow);
            DockPanel.SetDock(documentRow, Dock.Top);
            root.Children.Add(documentRow);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            DockPanel.SetDock(tools, Dock.Top);
            DockPanel.SetDock(notice, Dock.Bottom);
            DockPanel.SetDock(rail, Dock.Left);
            root.Children.Add(tools);
            root.Children.Add(notice);
            root.Children.Add(rail);

            window.Content = root;
            var undo = new Stack<string>();
            var redo = new Stack<string>();
            PageSession session = null!;
            void Inspect(bool show)
            {
                session.Expanded = show;
                session.Inspect?.Invoke(show);
            }
            session = new PageSession(Checkpoint, () => Restore(undo, redo), () => Inspect(false));
            root.Children.Add(session.Host);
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
                    // Embedded setup has no modal wait. Changes are committed before every page transition.
                    OpenSimpleEditWindowAsync(item, window, state.Text, state.Shapes, session).GetAwaiter().GetResult();
                }
                session.Rotate?.Invoke(state.Angles.GetValueOrDefault(item.PageNumber));
                counter.Text = $"{list.SelectedIndex + 1} / {order.Count}";
                notice.Text = $"{list.Selection.Count}ページ選択中  ·  文字 {state.Text.Count}件  図形 {state.Shapes.Count}件";
            }
            void Restore(Stack<string> from, Stack<string> to)
            {
                if (from.Count == 0) return;
                to.Push(JsonSerializer.Serialize(Snapshot()));
                session.Commit = null;
                session.Page = 0;
                state = JsonSerializer.Deserialize<SingleWork>(from.Pop())!;
                order.Clear();
                foreach (var n in state.Order) order.Add(pages[n-1]);
                list.SelectedIndex = state.Index;
                Refresh();
            }
            void Checkpoint()
            {
                undo.Push(JsonSerializer.Serialize(Snapshot()));
                redo.Clear();
            }
            bool busy = false;
            window.Closing += (_, e) => e.Cancel = busy;
            Panel group = edit;
            void Add(string name, Func<Task> action)
            {
                var button = PreviewAction(name, name == "別名で保存");
                button.Classes.Add("preview-action");
                button.Click += async (_, _) =>
                {
                    if (busy) return;
                    try { await action(); }
                    catch (Exception ex) { Program.TraceGuiVerification(ex.ToString()); notice.Text = FriendlyErrorFormatter.ToUserMessage(ex); }
                    finally { root.IsEnabled = true; busy = false; }
                };
                group.Children.Add(button);
            }
            void Simple(string name, Action action) => Add(name, () => { action(); return Task.CompletedTask; });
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
            home.Click += (_, _) => { if (!busy) window.Close(); };
            group = commands;
            Simple("元に戻す", () => Restore(undo, redo));
            Simple("やり直す", () => Restore(redo, undo));
            group = edit;
            Simple("文字と図形", () => Inspect(!session.Expanded));
            Simple("↑", () => Move(-1));
            Simple("↓", () => Move(1));
            Simple("削除", () => {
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
            Simple("左回転", () => RotatePages(-90));
            Simple("右回転", () => RotatePages(90));
            group = commands;
            async Task SwitchDocument(bool resume)
            {
                SingleWork? loaded = null;
                string? source;
                if (resume)
                {
                    if (!File.Exists(draft)) { notice.Text = "保存された作業がありません。"; return; }
                    loaded = JsonSerializer.Deserialize<SingleWork>(await File.ReadAllTextAsync(draft)) ?? throw new InvalidDataException();
                    source = loaded.Source;
                    if (File.GetLastWriteTimeUtc(source).Ticks != loaded.Modified)
                        throw new IOException("元のPDFが変更されているか、見つかりません。");
                }
                else
                {
                    var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                        Title = "PDFを開く", FileTypeFilter = new[] { FilePickerFileTypes.Pdf } });
                    source = files.FirstOrDefault()?.TryGetLocalPath();
                    if (source == null) return;
                }
                var confirm = new Window { Title = "作業の切り替え", SizeToContent = SizeToContent.WidthAndHeight,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var cancel = PreviewAction("キャンセル");
                var proceed = PreviewAction("開く", true);
                cancel.Click += (_, _) => confirm.Close(false);
                proceed.Click += (_, _) => confirm.Close(true);
                confirm.Content = new StackPanel { Margin = new Thickness(20), Spacing = 14, Children = {
                    new TextBlock { Text = "現在の未保存の変更を破棄して開きますか？" },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { cancel, proceed } }
                } };
                if (!await confirm.ShowDialog<bool>(window)) return;
                nextPath = source;
                nextDraft = loaded;
                window.Close();
            }
            Add("開く", () => SwitchDocument(false));
            Add("文書情報", async () => {
                if (await EditPropertiesAsync(window, state.Properties) is { } value)
                {
                    Checkpoint();
                    state = state with { Properties = value };
                }
            });
            Simple("作業を保存", () => {
                Directory.CreateDirectory(WorkFolder);
                var temp = draft + Guid.NewGuid().ToString("N");
                try { File.WriteAllText(temp, JsonSerializer.Serialize(Snapshot())); File.Move(temp, draft, true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                notice.Text = "作業を保存しました";
            });
            async Task Export(bool single)
            {
                var rows = Selected();
                if (single && rows.Length == 0) return;
                var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                    Title = single ? "選択ページのみ出力" : "別名で保存", DefaultExtension = "pdf", FileTypeChoices = new[] { FilePickerFileTypes.Pdf },
                    SuggestedFileName = Path.GetFileNameWithoutExtension(path) + (single ? "-page.pdf" : "-edited.pdf") });
                if (file?.TryGetLocalPath() is not { } destination) return;
                if (File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("元のPDFが変更されています。");
                busy = true;
                root.IsEnabled = false;
                session.Commit?.Invoke();
                var request = MakeEditRequest(new[] { path }, destination, passwords, state.Text, state.Shapes)
                    with { PageOrder = single ? rows.Select(i => order[i].PageNumber).ToArray() : Snapshot().Order, Rotations = state.Angles };
                OutputProperties.Current.Value = state.Properties;
                var result = await _pdfDocumentService.SimpleEditAsync(request, new Progress<ConversionProgress>(), default);
                notice.Text = "保存しました  " + result.OutputPaths.Single();
            }
            group = edit;
            Add("選択ページのみ出力", () => Export(true));
            group = commands;
            Add("作業を開く", () => SwitchDocument(true));
            Add("別名で保存", () => Export(false));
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
                var box = new ComboBox { ItemsSource = options, SelectedIndex = 0, Margin = new Thickness(4,0),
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
                        Title = "このページを画像に保存", DefaultExtension = extension,
                        FileTypeChoices = new[] { new FilePickerFileType(png ? "PNG" : "JPEG") { Patterns = new[] { "*." + extension } } },
                        SuggestedFileName = $"{Path.GetFileNameWithoutExtension(path)}-{list.SelectedIndex + 1}.{extension}" });
                    destination = file?.TryGetLocalPath();
                    if (destination == null) return;
                    destination = Path.ChangeExtension(destination, extension);
                }
                if (File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("元のPDFが変更されています。");
                session.Commit?.Invoke();
                busy = true;
                root.IsEnabled = false;
                notice.Text = ocr ? "認識中…" : "画像を保存しています…";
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
                        await ShowPreviewText(window, string.Join(Environment.NewLine, lines.Skip(1)).Trim());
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
                        notice.Text = "保存しました  " + saved;
                    }
                }
                finally { directory.Delete(true); }
            }
            var selectors = new[] { "PDF編集", "PDF変換", "OCR" }.Select(label => PreviewAction(label)).ToArray();
            void SelectMode(int index)
            {
                edit.IsVisible = index == 0;
                convert.IsVisible = index == 1;
                recognize.IsVisible = index == 2;
                if (index != 0 && session.Expanded) Inspect(false);
                foreach (var button in commands.Children.OfType<Button>())
                    button.IsVisible = index == 0 || button.Content as string is "作業を保存" or "開く" or "作業を開く";
                foreach (var selector in selectors)
                {
                    var active = selector == selectors[index];
                    selector.Background = PreviewBrush(active ? "GlassAccentBrush" : "GlassButtonBrush");
                    selector.Foreground = PreviewBrush(active ? "AccentTextBrush" : "TextPrimaryBrush");
                    selector.FontWeight = active ? FontWeight.Bold : FontWeight.Normal;
                }
            }
            foreach (var selector in selectors)
            {
                selector.Classes.Add("preview-action");
                selector.MinWidth = 76;
                selector.HorizontalContentAlignment = HorizontalAlignment.Center;
                selector.Click += (_, _) => SelectMode(Array.IndexOf(selectors, selector));
                modes.Children.Add(selector);
            }
            SelectMode(0);
            list.SelectionChanged += (_, _) => Refresh();
            list.SelectedIndex = Math.Clamp(state.Index, 0, order.Count - 1);
            Refresh();
            await window.ShowDialog(this);
            _singleWork = Snapshot();
        }
        catch (Exception ex) { await ShowMessageAsync("PDF編集", FriendlyErrorFormatter.ToUserMessage(ex)); }
        finally { if (pages != null) DisposeOcrPages(pages); _showingSingle = false; }
        if (nextPath != null)
        {
            var previous = _singleWork;
            _singleWork = nextDraft;
            await OpenDesktopEditorAsync(nextDraft == null ? nextPath : null);
            _singleWork ??= previous;
        }
    }

    private static async Task ShowPreviewText(Window owner, string text)
    {
        var result = new Window { Title = "文字認識結果（要確認）", Width = 560, Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var copy = new Button { Content = "コピー", HorizontalAlignment = HorizontalAlignment.Right };
        copy.Click += async (_, _) => {
            try { if (result.Clipboard == null) return; await result.Clipboard.SetTextAsync(text); copy.Content = "コピーしました"; }
            catch (Exception) { copy.Content = "コピーできませんでした"; }
        };
        DockPanel.SetDock(copy, Dock.Bottom);
        result.Content = new DockPanel { Margin = new Thickness(16), Children = {
            copy, new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0,0,0,10) }
        } };
        await result.ShowDialog(owner);
    }
}
