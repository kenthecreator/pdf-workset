using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using PDFWorkset.Services;
using SkiaSharp;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    private const string PrintSettingsHint = "システムの印刷画面でプリンターを選び、「プロパティ」で用紙サイズ、片面・両面、長辺とじ・短辺とじ、カラー・白黒、印刷品質を設定します。選べる項目は機種によって異なります。";
    private enum PrintChoice { Close, Print, Save }

    private async Task<PrintChoice> ShowPrintPreview(Window owner, string path, int count)
    {
        var dialog = new Window {
            Title = "印刷プレビュー", Width = owner.Bounds.Width * .91, Height = owner.Bounds.Height * .88,
            MinWidth = 600, MinHeight = 400, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var heading = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var counter = new TextBlock {
            Name = "PrintPageCounter", Text = $"1 / {count}", MinWidth = 54,
            TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White
        };
        var page = new Image { Stretch = Stretch.Uniform };
        var scroll = new ScrollViewer {
            Content = page, Padding = new Thickness(12),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Background = Brush.Parse("#242424")
        };
        var index = 0;
        double zoom = 1;
        Bitmap? bitmap = null;
        void Scale(double factor)
        {
            zoom = Math.Clamp(factor, .5, 5);
            if (bitmap == null) return;
            var fit = Math.Min((scroll.Bounds.Width - 32) / bitmap.Size.Width, (scroll.Bounds.Height - 32) / bitmap.Size.Height);
            page.Width = bitmap.Size.Width * Math.Max(.01, fit) * zoom;
            page.Height = bitmap.Size.Height * Math.Max(.01, fit) * zoom;
        }
        Button ActionButton(string title, Action run)
        {
            var button = new Button { Content = title, VerticalAlignment = VerticalAlignment.Center };
            button.Click += (_, _) => run();
            return button;
        }
        var previous = new Button { Content = "‹" };
        var next = new Button { Content = "›" };
        previous.Click += (_, _) => Display(index - 1);
        next.Click += (_, _) => Display(index + 1);
        void Display(int target)
        {
            if (target < 0 || target >= count) return;
            try
            {
                using var file = File.OpenRead(path);
                var size = PDFtoImage.Conversion.GetPageSize(file, target, leaveOpen: true);
                file.Position = 0;
                using var pixels = WindowsPrinting.Render(file, target, 1800);
                using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = png.AsStream();
                var old = bitmap;
                page.Source = bitmap = new Bitmap(stream);
                old?.Dispose();
                var w = (int)Math.Round(size.Width * 25.4 / 72);
                var h = (int)Math.Round(size.Height * 25.4 / 72);
                var paper = Math.Min(w,h) == 210 && Math.Max(w,h) == 297 ? "A4" : $"{w} × {h} mm";
                heading.Text = $"印刷プレビュー（{paper}・{(w > h ? "横向き" : "縦向き")}）";
                index = target;
                previous.IsEnabled = index > 0;
                next.IsEnabled = index + 1 < count;
                counter.Text = $"{index + 1} / {count}";
                scroll.Offset = default;
                Scale(zoom);
            }
            catch (Exception ex)
            {
                heading.Text = FriendlyErrorFormatter.ToUserMessage(ex);
            }
        }
        var header = new DockPanel { Margin = new Thickness(16,10) };
        heading.Foreground = PreviewBrush("TextPrimaryBrush");
        var actions = PreviewRow();
        actions.Children.Add(ActionButton("PDFを保存", () => dialog.Close(PrintChoice.Save)));
        actions.Children.Add(ActionButton("閉じる", () => dialog.Close(PrintChoice.Close)));
        foreach (var button in actions.Children.OfType<Button>())
        {
            button.Background = PreviewBrush("GlassButtonBrush");
            button.Foreground = PreviewBrush("TextPrimaryBrush");
            button.BorderBrush = PreviewBrush("ButtonBorderBrush");
        }
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(heading);
        var tools = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(12,6) };
        var center = PreviewRow();
        center.Children.Add(ActionButton("−", () => Scale(zoom / 1.25)));
        center.Children.Add(ActionButton("＋", () => Scale(zoom * 1.25)));
        center.Children.Add(ActionButton("全体表示", () => Scale(1)));
        center.Children.Add(previous);
        center.Children.Add(counter);
        center.Children.Add(next);
        var print = ActionButton("印刷設定と印刷…", () => dialog.Close(PrintChoice.Print));
        ToolTip.SetTip(print, PrintSettingsHint);
        print.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(center, 1);
        Grid.SetColumn(print, 2);
        tools.Children.Add(center);
        tools.Children.Add(print);
        var bar = new Border { Background = Brush.Parse("#383838"), Child = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Dark, Child = tools } };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(bar, Dock.Top);
        dialog.Content = new DockPanel { Background = PreviewBrush("AppBackgroundBrush"), Children = { header, bar, scroll } };
        scroll.SizeChanged += (_, _) => Scale(zoom);
        dialog.KeyDown += (_, e) => {
            if (e.Key == Key.Escape) dialog.Close(PrintChoice.Close);
            if (e.Key == Key.PageDown) Display(index + 1);
            if (e.Key == Key.PageUp) Display(index - 1);
        };
        dialog.Opened += (_, _) => Display(0);
        try { return await dialog.ShowDialog<PrintChoice>(owner); }
        finally { page.Source = null; bitmap?.Dispose(); }
    }
}
