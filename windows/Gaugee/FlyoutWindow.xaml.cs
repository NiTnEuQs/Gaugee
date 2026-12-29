using System.Windows;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace Gaugee;

public partial class FlyoutWindow : Window
{
    long hiddenAt;

    internal event Action? OpenRequested;
    internal event Action? QuitRequested;

    public FlyoutWindow()
    {
        InitializeComponent();
        Native.RoundCorners(this);
        Deactivated += (_, _) => { if (IsVisible) { Hide(); hiddenAt = Environment.TickCount64; } };
        SizeChanged += (_, _) => { if (IsVisible) PlaceAboveTray(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
    }

    internal void ShowDevices(List<DeviceRow> rows)
    {
        List.ItemsSource = rows;
        Status.Text = "Aucun périphérique connecté.";
        Status.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowAgents(List<Agent> agents) => AgentList.ItemsSource = agents;

    internal void Toggle()
    {
        // Cliquer sur l'icône désactive d'abord le volet : sans ce délai, il se rouvrirait aussitôt.
        if (Environment.TickCount64 - hiddenAt < 300) return;
        Show();
        PlaceAboveTray();
        Activate();
    }

    void PlaceAboveTray() => Native.Place(this, Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea, 1, 1, 12);

    void OnOpen(object sender, RoutedEventArgs e) => OpenRequested?.Invoke();
    void OnQuit(object sender, RoutedEventArgs e) => QuitRequested?.Invoke();
}
