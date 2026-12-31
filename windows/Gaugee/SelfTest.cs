using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace Gaugee;

/// <summary>Vérifie le décodage des batteries : « Gaugee.exe --selftest [dossier des captures] » renvoie 0 si tout est bon.</summary>
static class SelfTest
{
    public static int Run(string? folder)
    {
        byte[] Pad(int size, byte id, int offset, byte status) { var r = new byte[size]; r[0] = id; r[offset] = status; return r; }
        // Réponse réelle du service Flydigi (identifiants de la manette masqués).
        var flydigi = Convert.FromHexString("08812010012A2B0A290A1B436F6E74726F6C6C65722028466C796469676920564144455234291001180222026634400148" + "04");
        System.Text.Json.JsonElement Json(string s) => System.Text.Json.JsonDocument.Parse(s).RootElement;
        string Quotas(List<Quota> list) => string.Join(" ", list.Select(q => $"{q.Minutes}:{q.Percent}:{q.Reset?.UtcDateTime.Hour}"));
        string Claude(string available, string limits)
        {
            try { return Quotas(Subscriptions.ParseClaude(Json("{\"response\":{\"response\":{\"rate_limits_available\":" + available + ",\"rate_limits\":" + limits + "}}}"))); }
            catch (Exception e) when (e.Message.StartsWith("Non connecté")) { return "non connecté"; }
            catch (Exception e) when (e.Message.StartsWith("Cet abonnement")) { return "sans limites"; }
        }
        var agents = Agents.Parse("""[{"pid":1,"cwd":"C:\\Dev\\Site","kind":"interactive","startedAt":1,"sessionId":"a","name":"site-25","status":"busy"},{"pid":2,"cwd":"/x/api/","kind":"interactive","startedAt":2,"sessionId":"b","status":"waiting","waitingFor":"permission prompt"},{"pid":3,"cwd":"/x","kind":"interactive","startedAt":3,"sessionId":"c","status":"idle"},{"id":"d","cwd":"/x","kind":"background","startedAt":4,"state":"working"},{"id":"e","cwd":"/x","kind":"background","startedAt":5,"state":"done","status":"idle"},{"id":"f","cwd":"/x","kind":"background","startedAt":6,"state":"blocked","name":"tests"}]""");
        string Release(string tag, string name, string digest) =>
            $$"""{"tag_name":"{{tag}}","html_url":"https://page","assets":[{"name":"captures.zip","digest":"sha256:00","browser_download_url":"https://zip"},{"name":"{{name}}","digest":{{digest}},"browser_download_url":"https://exe"}]}""";
        var update = Updates.Parse(Release("v1.10", "Gaugee-Setup-1.10.exe", "\"sha256:AB\""), "1.9");
        var results = new[]
        {
            Logitech.ParseLevel(new byte[] { 36, 4, 0 }) == new Battery(36, false),
            Logitech.ParseLevel(new byte[] { 80, 8, 1 }) == new Battery(80, true),
            Logitech.ParseLevel(null) is null,
            Logitech.ParseVoltage(new byte[] { 0x0E, 0xE3, 0 }) == new Battery(50, false),    // 3811 mV
            Logitech.ParseVoltage(new byte[] { 0x10, 0x68, 0x80 }) == new Battery(100, true), // 4200 mV
            Logitech.ParseVoltage(new byte[] { 0x0C, 0, 0 }) == new Battery(0, false),
            SonyPad.Parse(Pad(64, 0x01, 53, 0x17), false, false) == new Battery(75, true),
            SonyPad.Parse(Pad(78, 0x31, 54, 0x0A), false, true) == new Battery(100, false),
            SonyPad.Parse(Pad(78, 0x31, 54, 0x2A), false, true) == new Battery(100, false),
            SonyPad.Parse(Pad(78, 0x01, 54, 0x05), false, true) is null,                      // rapport Bluetooth simplifié
            SonyPad.Parse(Pad(64, 0x01, 30, 0x13), true, false) == new Battery(35, true),
            SonyPad.Parse(Pad(547, 0x11, 32, 0x08), true, true) == new Battery(85, false),
            Flydigi.Parse(flydigi) is [{ Name: "Controller (Flydigi VADER4)", Cable: false, Battery: 4 }],
            Flydigi.Parse(new byte[] { 0x08, 0x82, 0x20 }) is null,                           // autre message du service
            Flydigi.ToBattery(4) == new Battery(80, false) && Flydigi.ToBattery(6) is null,
            DeviceRow.ColorFor(20) != DeviceRow.ColorFor(21) && DeviceRow.ColorFor(50) != DeviceRow.ColorFor(51),
            DeviceScanner.SplitOutput("Haut-parleurs (Realtek(R) Audio)") == ("Haut-parleurs", "Realtek(R) Audio"),
            DeviceScanner.IsBluetooth(@"BTHENUM\Dev_001122334455\7&1&0&BluetoothDevice_001122334455") && !DeviceScanner.IsBluetooth(@"BTHENUM\{00001124}\7"),
            DeviceScanner.SplitOutput("Enceintes") == ("Enceintes", null),
            Speakers.Tone(2, false) is [0, 0, .., < 0, < 0] tone && tone.Max() == 655 && tone.Min() == -655,   // boucle sans clic, 2 %
            VolumeDrag.Target(50, 20, 900, 900) == 70 && VolumeDrag.Target(50, -80, 900, 900) == 0,
            VolumeDrag.Target(40, 30, 900, 30) == 100 && VolumeDrag.Target(40, 0, 0, 0) == 40,      // bord droit tout proche
            Speakers.Tone(0, true).All(v => v == 0) && Speakers.Tone(40, false).Max() == 13106 && Speakers.Tone(10, true).Max() is > 3200 and <= 3276,
            Settings.Parse("""{"AwakeLevels":{"a":99}}""") is var levels && levels.AwakeLevel("a") == 40 && levels.AwakeLevel("b") == 10,
            MainWindow.MergeOrder(new() { "a", "absent", "b" }, new() { "b", "a", "c" }).SequenceEqual(new[] { "b", "absent", "a", "c" }),
            MainWindow.MergeOrder(new(), new() { "b", "a" }).SequenceEqual(new[] { "b", "a" }),
            Claude("true", """{"five_hour":{"utilization":23.6,"resets_at":"2026-01-02T18:00:00Z"},"seven_day":{"utilization":null,"resets_at":null}}""") == "300:24:18",
            Claude("true", "null") == "" && Claude("false", "null") == "non connecté" && Claude("false,\"subscription_type\":\"pro\"", "null") == "sans limites",
            Quotas(Subscriptions.ParseCodex(Json("""{"id":1,"result":{"rateLimits":{"primary":{"usedPercent":7,"windowDurationMins":300,"resetsAt":1767376800},"secondary":{"usedPercent":150,"windowDurationMins":10080,"resetsAt":null}}}}"""))) == "300:7:18 10080:100:",
            Quotas(Subscriptions.ParseGrok(Json("""{"status":"ok","usedPercent":41.2,"partialFailure":null,"period":"weekly","resetsAt":"2026-01-02T18:00:00Z"}"""))) == "10080:41:18",
            Quotas(Subscriptions.ParseMuse(Json("""{"schemaVersion":1,"allowance":{"window":{"usedPercent":12,"resetsAtMs":1767376800000,"windowDurationMins":300},"weekly":null}}"""))) == "300:12:18",
            Subscriptions.ToRow("x", "Muse Code", new(10080, 90, null), default) is { Id: "x:10080", Label: "Muse 7j", Connection: "Semaine", Note: null, Battery.Percent: 90 } week
                && new DeviceRow(week, new()) is { Shown: false, Percent: 90 } used && used.Color == DeviceRow.ColorFor(10),
            Settings.Parse("{}") is { Position: 2, Margin: 8 } corner && corner.Anchor() == (1, 0) && corner.Cell() == 2,
            Settings.Parse("""{"X":0.5,"Y":1,"Margin":-5}""") is { Margin: 0 } low && low.Anchor() == (0.5, 1) && low.Cell() == 7,
            Settings.Parse("""{"X":0.3,"Y":9}""") is var free && free.Anchor() == (0.3, 1) && free.Cell() == -1,
            OverlayWindow.Snap(24, 1000) == 0 && OverlayWindow.Snap(-300, 1000) == 0 && OverlayWindow.Snap(976, 1000) == 1,
            OverlayWindow.Snap(250, 1000) == 0.25 && OverlayWindow.Snap(100, -5) == 0,
            Settings.Parse("""{"Position":99,"Opacity":0,"Hidden":null,"Awake":null,"Volumes":null}""") is { Position: 8, Opacity: 0.2, Hidden.Count: 0, Awake.Count: 0, Volumes.Count: 0 },
            new DeviceRow(new("a", "A", Kind.Speaker, "", null, Output: "o"), new()) is { Shown: false, IsSound: true, Percent: null },
            new DeviceRow(new("a", "A", Kind.Headset, "", new(40, false), Output: "o"), new()) { Volume = new(80, true) } is { Shown: true, IsSound: false, Percent: 40 },
            string.Join(" ", agents.Select(a => a.Id)) == "b f a d",                                       // en attente d'abord, sans les inactifs
            agents[0] is { Name: "api", Waiting: true, Details: "Claude Code · attend votre autorisation" },
            agents[2] is { Name: "site-25", Waiting: false, Details: "Claude Code · au travail · Site" },
            Agents.Parse("[]").Count == 0 && Agents.Summary(new()) == "Aucun agent au travail.",
            Agents.Summary(agents) == "2 agents au travail, 2 agents vous attendent.",
            Agents.Shorten(agents).Count == 4 && Agents.Shorten(agents.Concat(agents).ToList()) is [_, _, _, { Name: "+5", Waiting: true }],
            Settings.Parse("{}").Agents,
            update == new Update("1.10", "https://exe", "AB", "https://page"),
            Updates.Parse(Release("v1.9", "Gaugee-Setup-1.9.exe", "\"sha256:AB\""), "1.9") is null,
            Updates.Parse(Release("v2.0", "Gaugee-Setup-2.0.exe", "null"), "1.9") is { Version: "2.0", Url: null },    // sans empreinte : page seulement
            Updates.Parse(Release("v2.0", "autre.exe", "\"sha256:AB\""), "1.9") is { Url: null },
            Updates.IsNewer("1.5.1", "1.5") && !Updates.IsNewer("1.5.0", "1.5") && !Updates.IsNewer("1.4", "1.5") && !Updates.IsNewer("test", "1.5"),
            Updates.Status(null, true, "1.10") == "Gaugee est à jour." && Updates.Status(update, false, null) == "La version 1.10 est disponible.",
            Updates.Status(update, true, "1.9").EndsWith("à la fermeture de cette fenêtre.") && Updates.Status(update, true, "1.10").Contains("n'a pas pu"),
            Settings.Parse("{}") is { AutoUpdate: false, UpdateTried: null },
            Settings.Parse("{}") is { Names: true, NameWidth: 100 } && Settings.Parse("""{"NameWidth":9999}""") is { NameWidth: 300 },
            Overlay(folder),
            Dots(folder)
        };
        return Array.IndexOf(results, false) + 1; // code de sortie = numéro du premier test en échec
    }

    /// <summary>Dans l'indicateur, seul le point d'un agent au travail s'anime, sans changer la taille de l'indicateur.</summary>
    static bool Dots(string? folder)
    {
        var overlay = new OverlayWindow(new Settings { Opacity = 1 });
        overlay.ShowAgents(new() { new("w", "api", "", true), new("b", "site", "", false) });
        overlay.UpdateLayout();
        double width = overlay.ActualWidth;
        var waves = Find(overlay).ToList();
        var seen = new List<string>();
        bool still = true, moved = false;
        for (int i = 0; i < 5; i++)
        {
            var frame = new DispatcherFrame();
            new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (t, _) => { ((DispatcherTimer)t!).Stop(); frame.Continue = false; }, Dispatcher.CurrentDispatcher).Start();
            Dispatcher.PushFrame(frame);
            var state = waves.Select(w => (Scale: ((ScaleTransform)w.RenderTransform).ScaleX, w.Opacity)).ToList();
            seen.Add(string.Join(" ", state.Select(s => $"{s.Scale:0.00}/{s.Opacity:0.00}")));
            if (state.Count != 2) break;
            still &= state[0] == (1, 0);
            moved |= state[1] is { Scale: > 1.1, Opacity: > 0 and < 0.7 };
            if (folder is not null) Save(overlay, Path.Combine(folder, $"indicateur-agents-{i + 1}.png"));
        }
        bool sameSize = overlay.ActualWidth == width;
        overlay.ShowAgents(new());
        if (folder is not null) File.AppendAllText(Path.Combine(folder, "largeurs.txt"), $"\nanimations Windows {SystemParameters.ClientAreaAnimation}, points (taille/opacité) : {string.Join(" ; ", seen)}");
        return waves.Count == 2 && still && moved == SystemParameters.ClientAreaAnimation && sameSize;

        static IEnumerable<Ellipse> Find(DependencyObject parent) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
            .Select(i => VisualTreeHelper.GetChild(parent, i)).SelectMany(c => c is Ellipse { Name: "Wave" } e ? new[] { e } : Find(c));
    }

    static void Save(Window window, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2), (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        image.Render(window);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        png.Save(file);
    }

    /// <summary>Vrai indicateur, avec des appareils d'exemple ; les réglages de l'utilisateur ne sont ni lus ni modifiés.</summary>
    static bool Overlay(string? folder)
    {
        var settings = new Settings { Opacity = 1, Volumes = { "claude:300" } };
        var overlay = new OverlayWindow(settings);
        var rows = new List<DeviceRow>
        {
            new(new("m", "MX Master 3", Kind.Mouse, "", new(55, false)), settings),
            new(new("g", "DualSense Wireless Controller", Kind.Gamepad, "", new(18, true)), settings),
            new(new("claude:300", "Claude", Kind.Subscription, "", new(23, false), Label: "Claude 5h"), settings)
        };
        double Width(bool names, int width)
        {
            (settings.Names, settings.NameWidth) = (names, width);
            overlay.Apply(rows);
            overlay.UpdateLayout();
            return overlay.ActualWidth;
        }
        void Draw(string name)
        {
            if (folder is null) return;
            overlay.UpdateLayout();
            Save(overlay, Path.Combine(folder, name));
        }
        double none = Width(false, 100), all = Width(true, 300), cut = Width(true, 40), normal = Width(true, 100);
        Draw("indicateur.png");
        overlay.ShowUpdate("1.10");
        overlay.UpdateLayout();
        double update = overlay.ActualWidth;
        Draw("indicateur-maj.png");
        settings.Vertical = true;
        Width(true, 100);
        Draw("indicateur-vertical.png");
        overlay.ShowUpdate(null);
        overlay.Apply(new());
        if (folder is not null) File.WriteAllText(Path.Combine(folder, "largeurs.txt"), $"sans nom {none}, coupés à 40 {cut}, à 100 {normal}, à 300 {all}, avec MàJ {update}, visible {overlay.IsVisible}");
        // Deux noms de 40 pixels au plus, avec leur marge de 8 ; la coupe tombe entre deux lettres, donc un peu avant.
        return cut - none is > 60 and <= 97 && cut < normal && normal < all && update > normal + 20 && !overlay.IsVisible;
    }
}
