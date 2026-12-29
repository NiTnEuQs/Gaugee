using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Gaugee;

public partial class App : Application
{
    readonly DeviceScanner scanner = new();
    readonly Settings settings = Settings.Load();
    readonly Volumes volumes = new();
    List<Device>? devices;
    List<DeviceRow> rows = new(), subscriptions = new();
    List<Agent> agents = new();
    readonly Speakers speakers = new();
    bool scanning, scanAgain, asking, askAgain, guarding, guardAgain, speakersFailed, readingAgents, agentsOn;
    MainWindow main = null!;
    FlyoutWindow flyout = null!;
    OverlayWindow overlay = null!;
    Forms.NotifyIcon tray = null!;
    EventWaitHandle showSignal = null!;

    internal static string Version => Forms.Application.ProductVersion;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--selftest")) { Shutdown(SelfTest.Run()); return; }

        // Une seule instance : un second lancement ouvre la fenêtre de la première.
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Gaugee.Show", out bool first);
        bool trayOnly = e.Args.Contains(LoginLaunch.TrayArgument);
        if (!first) { if (!trayOnly) showSignal.Set(); Shutdown(); return; }

        // Thème Fluent clair/sombre automatique, fourni par .NET 9 et suivants.
        var theme = typeof(Application).GetProperty("ThemeMode");
        theme?.SetValue(this, theme.PropertyType.GetProperty("System")!.GetValue(null));

        main = new MainWindow(settings);
        flyout = new FlyoutWindow();
        overlay = new OverlayWindow(settings);
        settings.Changed += () =>
        {
            overlay.Apply(AllRows());
            KeepSpeakersAwake();
            if (settings.Agents != agentsOn) ReadAgents();
        };
        overlay.Moved += main.LoadPlacement;
        overlay.OpenRequested += ShowMain;
        main.DevicesChanged += Refresh;
        main.SignedIn += ReadSubscriptions;
        main.Reordered += () =>
        {
            rows = Sort(rows);
            main.ShowDevices(rows);
            flyout.ShowDevices(AllRows());
            settings.Save();
        };
        flyout.OpenRequested += ShowMain;
        flyout.QuitRequested += Quit;

        using var icon = GetResourceStream(new Uri("app.ico", UriKind.Relative)).Stream;
        tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize), Text = "Gaugee " + Version, Visible = true };
        tray.MouseClick += (_, _) => flyout.Toggle();
        tray.MouseDoubleClick += (_, _) => ShowMain();

        ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => Dispatcher.BeginInvoke(ShowMain), null, -1, false);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher).Start();
        new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => ReadVolumes(), Dispatcher).Start();

        new DispatcherTimer(TimeSpan.FromMinutes(5), DispatcherPriority.Background, (_, _) => ReadSubscriptions(), Dispatcher).Start();
        new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => ReadAgents(), Dispatcher).Start();

        if (!trayOnly) ShowMain();
        else ReadSubscriptions();
        Refresh();
        ReadAgents();
    }

    void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => { main.LoadPlacement(); overlay.Apply(AllRows()); });

    void ShowMain()
    {
        flyout.Hide();
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        ReadSubscriptions();
    }

    List<DeviceRow> AllRows() => rows.Concat(subscriptions.Where(r => r.Percent is not null)).ToList();

    async void ReadSubscriptions()
    {
        if (asking) { askAgain = true; return; }
        asking = true;
        try
        {
            do
            {
                askAgain = false;
                var found = await Task.Run(Subscriptions.Read);
                if (found.SequenceEqual(subscriptions.Select(r => r.Device))) continue;
                subscriptions = found.Select(d => new DeviceRow(d, settings)).ToList();
                main.ShowSubscriptions(subscriptions);
                flyout.ShowDevices(AllRows());
                overlay.Apply(AllRows());
            } while (askAgain);
        }
        finally { asking = false; }
    }

    async void ReadAgents()
    {
        agentsOn = settings.Agents;
        if (!agentsOn) { ShowAgents(new(new(), "")); return; }
        if (readingAgents) return;
        readingAgents = true;
        try
        {
            var reading = await Task.Run(Agents.Read);
            if (settings.Agents) ShowAgents(reading); // décoché entre-temps
        }
        finally { readingAgents = false; }
    }

    void ShowAgents(Agents.Reading reading)
    {
        main.ShowAgents(reading.Status);
        if (reading.Found.SequenceEqual(agents)) return;
        agents = reading.Found;
        flyout.ShowAgents(agents);
        overlay.ShowAgents(Agents.Shorten(agents));
    }

    async void Refresh()
    {
        if (scanning) { scanAgain = true; return; }
        scanning = true;
        try
        {
            do
            {
                scanAgain = false;
                var found = await Task.Run(scanner.Scan);
                if (devices is not null && found.SequenceEqual(devices)) { KeepSpeakersAwake(); continue; }
                devices = found;
                rows = Sort(devices.Select(d => new DeviceRow(d, settings) { VolumeRequested = (row, percent) => row.Volume = volumes.Set(row.Device.Output!, percent) }));
                ReadVolumes();
                main.ShowDevices(rows);
                flyout.ShowDevices(AllRows());
                overlay.Apply(AllRows());
                KeepSpeakersAwake();
            } while (scanAgain);
        }
        catch (Exception e) { main.ShowError("Lecture des périphériques impossible : " + (e.InnerException ?? e).Message); }
        finally { scanning = false; }
    }

    List<DeviceRow> Sort(IEnumerable<DeviceRow> list) =>
        list.OrderBy(r => settings.Order.IndexOf(r.Device.Id) is var i and >= 0 ? i : int.MaxValue).ToList();

    void ReadVolumes()
    {
        foreach (var row in rows.Where(r => r.IsSound)) row.Volume = volumes.Read(row.Device.Output!);
    }

    async void KeepSpeakersAwake()
    {
        // Une demande à la fois : deux réglages rapprochés pourraient sinon s'appliquer dans le désordre.
        if (guarding) { guardAgain = true; return; }
        guarding = true;
        do
        {
            guardAgain = false;
            await ApplySpeakers();
        } while (guardAgain);
        guarding = false;
    }

    async Task ApplySpeakers()
    {
        // Les sorties débranchées sont ignorées ; la prochaine lecture les reprend à leur retour.
        var wanted = (devices ?? new()).Where(d => d.Output is { } id && settings.Awake.Contains(id)).ToDictionary(d => d.Output!, d => new Signal(settings.AwakeLevel(d.Output!), settings.HighTone.Contains(d.Output!)));
        var failed = await Task.Run(() => speakers.Apply(wanted));
        if (failed.Count > 0) main.ShowError("Anti-veille impossible pour l'instant : une autre application utilise peut-être cette sortie audio. Nouvel essai dans 30 secondes.");
        else if (speakersFailed) main.ShowReady();
        speakersFailed = failed.Count > 0;
    }

    void Quit()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        tray.Dispose();
        speakers.Apply(new Dictionary<string, Signal>());
        Shutdown();
    }
}
