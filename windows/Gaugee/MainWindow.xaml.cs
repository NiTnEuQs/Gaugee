using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Gaugee;

public partial class MainWindow : Window
{
    readonly Settings settings;
    readonly DispatcherTimer plugged;
    Forms.Screen[] screens = Array.Empty<Forms.Screen>(); // même ordre que la liste déroulante
    bool loading = true;

    internal event Action? DevicesChanged, SignedIn, UpdateRequested;
    readonly HashSet<string> signingIn = new(); // connexions en cours

    internal MainWindow(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        List.ItemsSource = rows;
        VersionText.Text = "Gaugee " + App.Version;
        PositionGrid.ItemsSource = new[]
        {
            "En haut à gauche", "En haut au centre", "En haut à droite",
            "Au milieu à gauche", "Au centre", "Au milieu à droite",
            "En bas à gauche", "En bas au centre", "En bas à droite"
        };
        MarginSlider.Value = settings.Margin;
        OpacitySlider.Value = settings.Opacity * 100;
        NamesOn.IsChecked = settings.Names;
        NameSlider.Value = settings.NameWidth;
        OverlayOn.IsChecked = settings.OverlayEnabled;
        AgentsOn.IsChecked = settings.Agents;
        AutoUpdate.IsChecked = settings.AutoUpdate;
        (settings.Vertical ? VerticalLayout : HorizontalLayout).IsChecked = true;
        try
        {
            AutoStart.IsChecked = LoginLaunch.Enabled;
            if (LoginLaunch.Enabled) LoginLaunch.Enabled = true; // suit l'exécutable s'il a été déplacé
        }
        catch (Exception e) when (IsRegistryError(e)) { AutoStart.IsEnabled = false; }
        LoadPlacement();

        // Un branchement déclenche une rafale de messages : on attend qu'elle se calme.
        plugged = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        plugged.Tick += (_, _) => { plugged.Stop(); DevicesChanged?.Invoke(); };
        HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle()).AddHook((IntPtr _, int msg, IntPtr wp, IntPtr _, ref bool _) =>
        {
            if (msg == 0x219 && wp == (IntPtr)7) { plugged.Stop(); plugged.Start(); } // WM_DEVICECHANGE, DBT_DEVNODES_CHANGED
            return IntPtr.Zero;
        });
    }

    internal void LoadPlacement()
    {
        loading = true;
        screens = Forms.Screen.AllScreens;
        Screens.ItemsSource = screens.Select((s, i) =>
            $"Écran {i + 1} · {s.Bounds.Width} × {s.Bounds.Height}{(s.Primary ? " (principal)" : "")}").ToList();
        Screens.SelectedIndex = Array.FindIndex(screens, s => s.DeviceName == OverlayWindow.TargetScreen(settings).DeviceName);
        PositionGrid.SelectedIndex = settings.Cell();
        loading = false;
    }

    internal void ShowDevices(List<DeviceRow> devices)
    {
        if (dragging) return; // la liste à jour est redemandée dès que la ligne est lâchée
        if (!rows.SequenceEqual(devices))
        {
            pressed = null;
            rows.Clear();
            foreach (var row in devices) rows.Add(row);
        }
        ShowReady();
    }

    internal void ShowSubscriptions(List<DeviceRow> subscriptions)
    {
        SubscriptionList.ItemsSource = subscriptions;
        if (signingIn.Count == 0) SubscriptionStatus.Text = SubscriptionHelp;
    }

    const string SubscriptionHelp = "Part déjà utilisée. Cochez une période pour l'afficher dans l'indicateur.";

    async void OnSignIn(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not DeviceRow { Device: { Id: var id, Name: var name } } || !signingIn.Add(id)) return;
        var result = SubscriptionHelp;
        try
        {
            if (await Task.Run(() => Subscriptions.MissingFrom(id)) is { } site && MessageBox.Show(this,
                    $"Pour lire l'utilisation de {name}, Gaugee doit d'abord installer l'outil officiel fourni par {site}. Votre navigateur s'ouvrira ensuite pour la connexion.\n\nInstaller l'outil ?",
                    "Gaugee", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            SubscriptionStatus.Text = $"Connexion à {name} : suivez la page ouverte dans votre navigateur." + (id == "muse" ? " Fermez ensuite la fenêtre de Muse." : "");
            if (!await Task.Run(() => Subscriptions.SignIn(id))) result = $"L'outil de {name} n'a pas pu être installé. Vérifiez votre connexion Internet, puis réessayez.";
        }
        catch (Exception x) when (x is Win32Exception or InvalidOperationException) { result = $"Connexion à {name} impossible : {x.Message}"; }
        finally
        {
            signingIn.Remove(id);
            if (signingIn.Count == 0) SubscriptionStatus.Text = result;
            SignedIn?.Invoke();
        }
    }

    void OnLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        OpenPage(e.Uri.AbsoluteUri);
    }

    internal static void OpenPage(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { } // aucun navigateur par défaut
    }

    internal void ShowReady()
    {
        Status.Text = List.Items.Count == 0 ? "Aucun périphérique connecté." : "Cochez les appareils à afficher dans l'indicateur. Glissez une ligne pour la déplacer.";
    }

    internal void ShowAgents(string status)
    {
        AgentStatus.Text = status;
        AgentStatus.Visibility = status == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ShowUpdate(string status, string action, bool busy)
    {
        UpdateStatus.Text = status;
        UpdateAction.Content = action;
        UpdateAction.IsEnabled = !busy;
    }

    void OnUpdate(object sender, RoutedEventArgs e) => UpdateRequested?.Invoke();

    internal void ShowError(string message) => Status.Text = message;

    void OnChanged(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        settings.OverlayEnabled = OverlayOn.IsChecked == true;
        settings.Agents = AgentsOn.IsChecked == true;
        settings.AutoUpdate = AutoUpdate.IsChecked == true;
        // Ne mémorise l'écran que sur choix explicite, pour y revenir s'il est débranché puis rebranché.
        if (sender == Screens && Screens.SelectedIndex >= 0) settings.Screen = screens[Screens.SelectedIndex].DeviceName;
        if (sender == PositionGrid && PositionGrid.SelectedIndex >= 0) (settings.Position, settings.X, settings.Y) = (PositionGrid.SelectedIndex, null, null);
        settings.Margin = (int)MarginSlider.Value;
        settings.Vertical = VerticalLayout.IsChecked == true;
        settings.Names = NamesOn.IsChecked == true;
        settings.NameWidth = (int)NameSlider.Value;
        settings.Opacity = OpacitySlider.Value / 100;
        settings.Save();
    }

    static bool IsRegistryError(Exception e) => e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException;

    void OnAutoStart(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        try { LoginLaunch.Enabled = AutoStart.IsChecked == true; }
        catch (Exception x) when (IsRegistryError(x))
        {
            loading = true;
            AutoStart.IsChecked = !AutoStart.IsChecked;
            loading = false;
            ShowError("Démarrage automatique non modifié : " + x.Message);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Fermer range l'application dans la zone de notification ; « Quitter » est dans le volet.
        e.Cancel = true;
        Hide();
    }
}
