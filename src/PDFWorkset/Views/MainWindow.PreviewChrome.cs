using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    // Keep tool names independent of glyphs for keyboard and screen-reader users.
    private Button PreviewAction(string name, bool primary = false, bool grouped = false)
    {
        var label = name switch
        {
            "↑" => "前へ移動", "↓" => "後ろへ移動", "ページを削除" => "ページを削除",
            "◐" => "ライト／ダーク", _ => name
        };
        var glyph = name switch
        {
            "印刷" => "M6 8 V3 H18 V8 M6 17 H3 V8 H21 V17 H18 M6 14 H18 V21 H6 Z M17 11 H18",
            "印刷プレビュー" => "M13 21 H4 V3 H15 L19 7 V10 M15 3 V7 H19 M18 15 A4 4 0 1 1 10 15 A4 4 0 1 1 18 15 M17 18 L21 22",
            "元に戻す" => "M9 4 L3 10 L9 16 M3 10 H14 Q21 10 21 17 V20",
            "やり直す" => "M15 4 L21 10 L15 16 M21 10 H10 Q3 10 3 17 V20",
            "左回転" => "M3 3 V10 H10 M3 10 A9 9 0 1 1 5 18",
            "右回転" => "M21 3 V10 H14 M21 10 A9 9 0 1 0 19 18",
            "↑" => "M4 11 L12 3 L20 11 M12 3 V21",
            "↓" => "M4 13 L12 21 L20 13 M12 21 V3",
            "ページを削除" => "M3 6 H21 M8 6 V3 H16 V6 M5 6 L6 21 H18 L19 6 M10 10 V17 M14 10 V17",
            "前のページ" => "M15 4 L7 12 L15 20",
            "次のページ" => "M9 4 L17 12 L9 20",
            "縮小" => "M4 12 H20",
            "拡大" => "M4 12 H20 M12 4 V20",
            "通常版" => "M2 11 L12 2 L22 11 M5 9 V21 H10 V14 H14 V21 H19 V9",
            "文字と図形" => "M12 4 H3 V21 H20 V12 M8 16 L9 12 L19 2 L22 5 L12 15 Z",
            "作業を保存" => "M3 3 H17 L21 7 V21 H3 Z M7 3 V9 H16 V3 M7 21 V14 H17 V21",
            _ => null
        };
        var withLabel = name is "通常版" or "文字と図形" or "作業を保存";
        var iconOnly = (glyph != null && !withLabel) || name == "◐";
        var button = new Button {
            Content = name, Tag = name, Padding = iconOnly ? new Thickness(0) : new Thickness(11,0),
            MinWidth = 28, MinHeight = 28, Height = 28, CornerRadius = new CornerRadius(14),
            FontSize = name == "◐" ? 17 : 12, FontWeight = FontWeight.Medium,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = grouped ? Brushes.Transparent : PreviewBrush(primary ? "GlassAccentBrush" : "GlassButtonBrush"),
            BorderBrush = grouped ? Brushes.Transparent : PreviewBrush("ButtonBorderBrush"),
            BorderThickness = new Thickness(1), Foreground = PreviewBrush(primary ? "AccentTextBrush" : "TextPrimaryBrush")
        };
        button.Classes.Add("preview-pill");
        button.PropertyChanged += (_, e) => {
            if (e.Property == IsEffectivelyEnabledProperty || e.Property == IsPointerOverProperty || e.Property == Button.IsPressedProperty)
                button.Opacity = !button.IsEffectivelyEnabled ? 0.44 : button.IsPressed ? 0.58 : button.IsPointerOver ? 0.78 : 1;
        };
        if (iconOnly) button.Width = 28;
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, name == "印刷" ? PrintSettingsHint : label);
        if (glyph != null)
        {
            var icon = new Canvas { Width = 24, Height = 24, Children = {
                new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(glyph), Stroke = button.Foreground,
                    StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round }
            } };
            var view = new Viewbox { Width = 16, Height = 16, Child = icon };
            button.Content = withLabel ? new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { view, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } } : view;
        }
        return button;
    }

    private static StackPanel PreviewRow(double spacing = 6) => new() {
        Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center
    };
}
