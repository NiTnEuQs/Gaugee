using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Gaugee;

public partial class OverlayWindow : Window
{
    readonly Settings settings;
    bool clickThrough = true, moved;
    (System.Drawing.Point Cursor, double X, double Y)? grabbed; // départ du geste ; X et Y : point saisi, en fraction de l'indicateur

    internal event Action? Moved, OpenRequested;

    internal OverlayWindow(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        Native.SetClickThrough(this, true);
        // Régler le volume ou déplacer l'indicateur ne doit pas retirer la main au jeu ou à l'app en cours.
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
        {
            const int mouseActivate = 0x21, noActivate = 3;
            if (msg != mouseActivate) return IntPtr.Zero;
            handled = true;
            return (IntPtr)noActivate;
        });
        new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Input, (_, _) => CatchClicks(), Dispatcher).Start();
        SizeChanged += (_, _) => { if (IsVisible) Place(); }; // éclair de charge qui apparaît ou disparaît
        // D'autres fenêtres « toujours au premier plan » peuvent passer devant : on reprend la tête.
        new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
            (_, _) => { if (IsVisible) Native.BringToTop(this); }, Dispatcher).Start();
    }

    internal static Forms.Screen TargetScreen(Settings s) =>
        Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == s.Screen) ?? Forms.Screen.PrimaryScreen!;

    internal void Apply(List<DeviceRow> devices)
    {
        List.ItemsSource = devices.Where(r => r.Shown && r.Percent is not null).ToList();
        Arrange();
    }

    // Liste à part : un agent qui démarre n'interrompt pas un réglage de volume en cours.
    internal void ShowAgents(List<Agent> agents)
    {
        AgentList.ItemsSource = agents;
        Arrange();
    }

    // Un rappel seulement : il ne fait pas apparaître à lui seul un indicateur vide.
    internal void ShowUpdate(string? version)
    {
        var visibility = version is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateItem.ToolTip = $"Gaugee {version} est disponible. Double-cliquez pour ouvrir la fenêtre.";
        if (UpdateItem.Visibility == visibility) return;
        UpdateItem.Visibility = visibility;
        Arrange();
    }

    void Arrange()
    {
        var orientation = settings.Vertical ? Orientation.Vertical : Orientation.Horizontal;
        Items.Orientation = orientation;
        List.Tag = AgentList.Tag = orientation;
        Opacity = settings.Opacity;
        if (!settings.OverlayEnabled || List.Items.Count + AgentList.Items.Count == 0) { Hide(); return; }
        Show();
        // Au premier affichage, Windows impose sa taille minimale : on redemande l'ajustement au contenu.
        SizeToContent = SizeToContent.Manual;
        SizeToContent = SizeToContent.WidthAndHeight;
        Place();
    }

    // Bouton déjà enfoncé en arrivant (glisser d'une autre app, visée dans un jeu) : le clic n'est pas pour nous.
    void CatchClicks()
    {
        if (!IsVisible || Mouse.Captured is not null) return;
        bool over = Native.Bounds(this).Contains(Forms.Cursor.Position);
        if (over && clickThrough && Forms.Control.MouseButtons != Forms.MouseButtons.None) return;
        if (over != clickThrough) return;
        clickThrough = !over;
        Native.SetClickThrough(this, clickThrough);
    }

    void Place()
    {
        var (x, y) = settings.Anchor();
        Native.Place(this, TargetScreen(settings).WorkingArea, x, y, settings.Margin);
    }

    // Avant la jauge et le déplacement, qui prendraient sinon le second clic.
    protected override void OnPreviewMouseDoubleClick(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDoubleClick(e);
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        OpenRequested?.Invoke();
    }

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (!((UIElement)sender).CaptureMouse()) return;
        var (cursor, box) = (Forms.Cursor.Position, Native.Bounds(this));
        grabbed = (cursor, (cursor.X - box.X) / (double)box.Width, (cursor.Y - box.Y) / (double)box.Height);
        moved = false;
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (grabbed is not { } g) return;
        var cursor = Forms.Cursor.Position;
        // Un simple clic qui tremble ne déplace rien.
        if (!moved && Math.Abs(cursor.X - g.Cursor.X) < 4 && Math.Abs(cursor.Y - g.Cursor.Y) < 4) return;
        moved = true;
        var screen = Forms.Screen.FromPoint(cursor);
        var (area, size, margin) = (screen.WorkingArea, Native.Bounds(this).Size, settings.Margin);
        settings.Screen = screen.DeviceName;
        settings.X = Snap(cursor.X - g.X * size.Width - area.X - margin, area.Width - 2 * margin - size.Width);
        settings.Y = Snap(cursor.Y - g.Y * size.Height - area.Y - margin, area.Height - 2 * margin - size.Height);
        Place();
    }

    void OnUp(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ReleaseMouseCapture();

    void OnReleased(object sender, MouseEventArgs e)
    {
        if (grabbed is null) return; // fin d'un réglage de volume
        grabbed = null;
        if (!moved) return;
        settings.Save();
        Moved?.Invoke();
    }

    /// <summary>Position en pixels dans la place disponible → fraction de 0 à 1, collée au bord à moins de 24 pixels.</summary>
    public static double Snap(double at, double room) => at <= 24 || room <= 0 ? 0 : at >= room - 24 ? 1 : at / room;
}
