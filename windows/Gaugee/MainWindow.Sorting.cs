using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

namespace Gaugee;

/// <summary>Tri des périphériques : glisser une ligne, ou Ctrl + flèche haut/bas au clavier.</summary>
public partial class MainWindow
{
    internal event Action? Reordered;

    readonly ObservableCollection<DeviceRow> rows = new();
    DeviceRow? pressed;
    Point pressedAt;
    bool dragging;

    static DeviceRow? RowOf(RoutedEventArgs e) => (e.OriginalSource as FrameworkElement)?.DataContext as DeviceRow;
    FrameworkElement? CardOf(DeviceRow row) => List.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;

    // Les cases, curseurs et jauges traitent eux-mêmes leur clic : il n'arrive pas jusqu'ici.
    void OnRowDown(object sender, MouseButtonEventArgs e) => (pressed, pressedAt) = (RowOf(e), e.GetPosition(this));

    void OnRowMove(object sender, MouseEventArgs e)
    {
        if (pressed is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        if (!dragging)
        {
            if (Math.Abs(e.GetPosition(this).Y - pressedAt.Y) < SystemParameters.MinimumVerticalDragDistance || !List.CaptureMouse()) return;
            dragging = true;
            List.Cursor = Cursors.SizeNS;
            CardOf(pressed)!.Opacity = .5;
        }

        DragTo(pressed, e.GetPosition);
    }

    void DragTo(DeviceRow row, Func<IInputElement, Point> mouse)
    {
        double edge = mouse(Scroller).Y;
        if (edge < 40) Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - 12);
        else if (edge > Scroller.ActualHeight - 40) Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + 12);

        // La ligne prend une place dès que la souris dépasse le milieu de celle qui l'occupe.
        int from = rows.IndexOf(row), to = from;
        bool Past(int i, bool down) => CardOf(rows[i]) is { } card && (down ? mouse(card).Y > card.ActualHeight / 2 : mouse(card).Y < card.ActualHeight / 2);
        while (to >= from && to + 1 < rows.Count && Past(to + 1, true)) to++;
        while (to <= from && to > 0 && Past(to - 1, false)) to--;
        MoveRow(from, to);
        CardOf(row)!.Opacity = .5;
    }

    void OnRowUp(object sender, MouseButtonEventArgs e) => EndDrag();
    void OnRowLost(object sender, MouseEventArgs e) => EndDrag();

    void OnRowKey(object sender, KeyEventArgs e)
    {
        if (dragging || Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Up or Key.Down) || RowOf(e) is not { } row) return;
        e.Handled = true;
        int from = rows.IndexOf(row), to = Math.Clamp(from + (e.Key == Key.Up ? -1 : 1), 0, rows.Count - 1);
        if (to == from) return;
        MoveRow(from, to);
        CardOf(row)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        SaveOrder();
    }

    void MoveRow(int from, int to)
    {
        if (from == to) return;
        rows.Move(from, to);
        List.UpdateLayout();
    }

    void EndDrag()
    {
        var row = pressed;
        pressed = null;
        if (!dragging) return;
        dragging = false;
        List.ReleaseMouseCapture();
        List.Cursor = null;
        if (CardOf(row!) is { } card) card.Opacity = 1;
        SaveOrder();
    }

    void SaveOrder()
    {
        settings.Order = MergeOrder(settings.Order, rows.Select(r => r.Device.Id).ToList());
        Reordered?.Invoke();
    }

    /// <summary>Applique le nouvel ordre des appareils visibles sans perdre la place de ceux qui sont débranchés.</summary>
    internal static List<string> MergeOrder(List<string> order, List<string> shown)
    {
        var next = new Queue<string>(shown);
        var merged = order.Distinct().Select(id => shown.Contains(id) ? next.Dequeue() : id).ToList();
        merged.AddRange(next);
        return merged;
    }
}
