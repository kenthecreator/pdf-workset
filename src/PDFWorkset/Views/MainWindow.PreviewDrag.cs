using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    // The insertion position is in the original order, before removing the dragged rows.
    private static Control PreviewPageList(ListBox list, Action<int[], int> drop)
    {
        var marker = new Border { Background = new SolidColorBrush(Color.Parse("#0078D4")), Height = 3,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, IsHitTestVisible = false, IsVisible = false };
        var host = new Grid { Children = { list, marker }, ClipToBounds = true };
        IPointer? pointer = null;
        Point start = default, position = default;
        int[] rows = [];
        int destination = -1;
        bool dragging = false;
        var scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        void Reset()
        {
            scroll.Stop();
            var previous = pointer;
            pointer = null;
            dragging = marker.IsVisible = false;
            destination = -1;
            if (previous?.Captured == list) previous.Capture(null);
        }
        void Target()
        {
            destination = -1;
            marker.IsVisible = false;
            if (position.X < 0 || position.X > list.Bounds.Width || position.Y < 0 || position.Y > list.Bounds.Height) return;
            double line = 0;
            foreach (var row in list.GetVisualDescendants().OfType<ListBoxItem>().OrderBy(list.IndexFromContainer))
            {
                var index = list.IndexFromContainer(row);
                if (index < 0 || row.TranslatePoint(default, list) is not { } top) continue;
                if (position.Y < top.Y + row.Bounds.Height / 2)
                {
                    destination = index;
                    line = top.Y;
                    break;
                }
                destination = index + 1;
                line = top.Y + row.Bounds.Height;
            }
            marker.Margin = new Thickness(4, Math.Clamp(line, 0, Math.Max(0,list.Bounds.Height-3)), 4, 0);
            marker.IsVisible = destination >= 0;
        }
        scroll.Tick += (_, _) => {
            if (!dragging || destination < 0) return;
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (viewer == null) return;
            if (position.Y < 22) viewer.LineUp();
            else if (position.Y > list.Bounds.Height - 22) viewer.LineDown();
            else return;
            Target();
        };
        list.AddHandler(InputElement.PointerPressedEvent, (_, e) => {
            if (e.KeyModifiers != KeyModifiers.None || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed ||
                e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } row) return;
            int index = list.IndexFromContainer(row);
            if (index < 0) return;
            start = e.GetPosition(list);
            rows = list.Selection.IsSelected(index) ? list.Selection.SelectedIndexes.Order().ToArray() : [index];
            pointer = e.Pointer;
        }, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, (_, e) => {
            if (e.Pointer != pointer || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
            position = e.GetPosition(list);
            if (!dragging)
            {
                if (Math.Abs(position.Y - start.Y) < 5) return;
                dragging = true;
                e.Pointer.Capture(list);
                scroll.Start();
            }
            Target();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(InputElement.PointerReleasedEvent, (_, e) => {
            if (pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            if (!dragging) { pointer = null; return; }
            position = e.GetPosition(list);
            Target();
            int target = destination;
            Reset();
            e.Handled = true;
            if (target >= 0) drop(rows, target);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.PointerCaptureLost += (_, e) => { if (e.Source == list && pointer == e.Pointer) Reset(); };
        list.DetachedFromVisualTree += (_, _) => Reset();
        return host;
    }
}
