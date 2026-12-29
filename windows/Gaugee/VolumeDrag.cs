using System.Windows;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace Gaugee;

/// <summary>Règle le volume en maintenant le clic sur une jauge de son : gauche baisse, droite augmente.</summary>
static class VolumeDrag
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(VolumeDrag), new PropertyMetadata(false, OnEnabled));
    public static void SetEnabled(DependencyObject o, bool value) => o.SetValue(EnabledProperty, value);
    public static bool GetEnabled(DependencyObject o) => (bool)o.GetValue(EnabledProperty);

    // Un seul glisser à la fois. En pixels d'écran, car l'indicateur change de largeur pendant le geste.
    static double startX;
    static int startPercent;

    static void OnEnabled(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var element = (FrameworkElement)o;
        element.MouseLeftButtonDown -= OnDown;
        element.MouseMove -= OnMove;
        element.MouseLeftButtonUp -= OnUp;
        element.Cursor = null;
        if (e.NewValue is not true) return;
        element.MouseLeftButtonDown += OnDown;
        element.MouseMove += OnMove;
        element.MouseLeftButtonUp += OnUp;
        element.Cursor = Cursors.SizeWE;
    }

    static void OnDown(object sender, MouseButtonEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.DataContext is not DeviceRow { Percent: { } percent } || !element.CaptureMouse()) return;
        (startX, startPercent) = (ScreenX(element, e), percent);
        e.Handled = true;
    }

    static void OnMove(object sender, MouseEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (!element.IsMouseCaptured || element.DataContext is not DeviceRow row) return;
        var screen = Forms.Screen.FromPoint(new((int)startX, Forms.Cursor.Position.Y)).Bounds;
        int percent = Target(startPercent, ScreenX(element, e) - startX, startX - screen.Left, screen.Right - 1 - startX);
        if (percent != row.Percent) row.RequestVolume(percent);
    }

    static void OnUp(object sender, MouseButtonEventArgs e) => ((FrameworkElement)sender).ReleaseMouseCapture();

    static double ScreenX(FrameworkElement element, MouseEventArgs e) => element.PointToScreen(e.GetPosition(element)).X;

    /// <summary>1 pixel = 1 %, ou davantage si le bord de l'écran est trop proche pour atteindre 0 ou 100 %.</summary>
    public static int Target(int start, double moved, double roomLeft, double roomRight)
    {
        double range = moved < 0 ? start : 100 - start, room = moved < 0 ? roomLeft : roomRight;
        return (int)Math.Clamp(Math.Round(start + moved * Math.Max(1, range / Math.Max(1, room))), 0, 100);
    }
}
