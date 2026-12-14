using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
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
    private bool _showingSingle;

    private IBrush PreviewBrush(string key) => (IBrush)Resources[key]!;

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
            var empty = path == null && state == null;
            var passwords = new Dictionary<string,string>();
            long modified = 0;
            pages = new();
            if (!empty)
            {
                path = Path.GetFullPath(path ?? state!.Source);
                if (!File.Exists(path)) throw new FileNotFoundException("元のPDFが見つかりません。", path);
                modified = File.GetLastWriteTimeUtc(path).Ticks;
                if (state != null && (state.Source != path || state.Modified != modified))
                    throw new InvalidDataException("元のPDFが変更されています。");
                if (RequiresPdfPassword(path))
                {
                    var password = await PromptForPdfPasswordAsync(path);
                    if (password == null) return;
                    passwords[path] = password;
                }
                pages = await Task.Run(() => CreatePdfPagePreviews(new[] { path }, passwords, false, "", default));
                if (pages.Count == 0) throw new InvalidDataException("ページを表示できません。");
            }
            path ??= "";
            state ??= new SingleWork(path, modified, Enumerable.Range(1, pages.Count).ToArray(),
                new(), new(), new(), new(), 0);
            var order = new ObservableCollection<PdfPagePreviewItem>(state.Order.Select(i => pages[i - 1]));
            var window = new Window { Icon = this.Icon, Title = empty ? AppIdentity.WindowTitle + " Preview" : $"{Path.GetFileName(path)} — {AppIdentity.WindowTitle}",
                Width = 1130, Height = 790, MinWidth = 820, MinHeight = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            window.Background = PreviewBrush("AppBackgroundBrush");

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
                        presenter.Background = row.IsSelected ? new SolidColorBrush(Color.Parse("#290078D4")) : Brushes.Transparent;
                        presenter.BorderBrush = row.IsSelected ? new SolidColorBrush(Color.Parse("#720078D4")) : Brushes.Transparent;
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
                Children = { new TextBlock { Text = empty ? window.Title : Path.GetFileName(path), FontWeight = FontWeight.SemiBold,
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
            var rail = PreviewCard(new DockPanel { Children = { heading, pageActions, list } });
            rail.Width = 130;
            rail.Background = PreviewBrush("GlassDarkPillBrush");
            var root = new DockPanel { Margin = new Thickness(6,0,6,6), Background = window.Background };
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
                actions["作業を開く"].IsEnabled = File.Exists(draft);
                foreach (var key in new[] { "作業を保存", "別名で保存", "文書情報" }) actions[key].IsEnabled = !empty;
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
            window.Closing += (_, e) => e.Cancel = busy;
            Panel group = edit;
            void Add(string name, Func<Task> action)
            {
                var button = PreviewAction(name, name == "別名で保存",
                    group == navigation || group == rotate || group == recognize || group == convert);
                actions.Add(name, button);
                button.Classes.Add("preview-action");
                button.Click += async (_, _) =>
                {
                    if (busy) return;
                    try { await action(); }
                    catch (Exception ex) { Program.TraceGuiVerification(ex.ToString()); notice.Text = FriendlyErrorFormatter.ToUserMessage(ex); }
                    finally { root.IsEnabled = true; busy = false; UpdateAvailability(); }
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
                if (empty)
                {
                    nextPath = source;
                    nextDraft = loaded;
                    window.Close();
                    return;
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
            placeholder.Click += (_, _) => actions["開く"].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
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
                        notice.Text = "保存しました  " + Path.GetFileName(saved);
                    }
                }
                finally { directory.Delete(true); }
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
            SelectMode(0);
            list.SelectionChanged += (_, _) => Refresh();
            UpdateAvailability();
            if (!empty) list.SelectedIndex = Math.Clamp(state.Index, 0, order.Count - 1);
            Refresh();
            await window.ShowDialog(this);
            if (!empty) _singleWork = Snapshot();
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
