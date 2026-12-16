using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PDFWorkset.Models;
using UglyToad.PdfPig;

namespace PDFWorkset.Views;

// The image and this layer share the canvas's LayoutTransform. Pointer positions
// are already in that canvas's unrotated coordinates.
internal sealed class PreviewTextLayer : Control
{
    private static readonly IBrush Highlight = new SolidColorBrush(Color.FromArgb(90, 48, 139, 255));
    private IReadOnlyList<PdfSelectableWord> characters = Array.Empty<PdfSelectableWord>();
    private readonly HashSet<int> selected = new();
    private Size pageSize;
    private Point start;
    private int? anchor;
    private int? last;

    public PreviewTextLayer() => IsHitTestVisible = false;
    public bool HasSelection => selected.Count != 0;
    public bool Dragging => anchor.HasValue;
    public string Text => PdfTextSelectionLogic.BuildText(characters, selected);

    public async Task LoadAsync(PdfPagePreviewItem item, string? password)
    {
        try
        {
            (pageSize, characters) = await Task.Run(() =>
            {
                using var pdf = PdfDocument.Open(item.PdfPath, new ParsingOptions { Password = password ?? "" });
                var page = pdf.GetPage(item.PageNumber);
                return (new Size(page.Width, page.Height), PdfTextSelectionLogic.ReadCharacters(page));
            });
        }
        catch (Exception ex)
        {
            // A page that PdfPig cannot parse can still be rendered and edited.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private Point ToPage(Point p) => new(p.X * pageSize.Width / Width, p.Y * pageSize.Height / Height);

    public bool Begin(Point point)
    {
        Clear();
        if (characters.Count == 0) return false;
        start = point;
        anchor = PdfTextSelectionLogic.HitCharacter(characters, ToPage(point));
        return Dragging;
    }

    public void Update(Point point)
    {
        if (anchor is not int first) return;
        var end = PdfTextSelectionLogic.IsDrag(start, point, 1)
            ? PdfTextSelectionLogic.FindCharacter(characters, ToPage(point)) : null;
        if (end == last) return;
        last = end;
        selected.Clear();
        if (end is int index) selected.UnionWith(PdfTextSelectionLogic.SelectRange(characters, first, index));
        InvalidateVisual();
    }

    public void End() => anchor = last = null;

    public void Clear()
    {
        End();
        selected.Clear();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (selected.Count == 0) return;
        var sx = Bounds.Width / pageSize.Width;
        var sy = Bounds.Height / pageSize.Height;
        foreach (var index in selected)
        {
            var c = characters[index];
            context.FillRectangle(Highlight, new Rect(c.Left * sx, c.Top * sy, c.Width * sx, c.Height * sy));
        }
    }
}
