using System.Collections.Concurrent;
using System.IO;

namespace Gaugee;

enum Kind { Other, Mouse, Keyboard, Gamepad, Headset, Microphone, Audio, Camera, Storage, Phone, Printer, Network, Speaker, Monitor, Subscription }

record Battery(int Percent, bool Charging);
record Device(string Id, string Name, Kind Kind, string Connection, Battery? Battery, bool Asleep = false, string? Note = null, string? Output = null, string? Label = null, bool SignIn = false);

/// <summary>Regroupe les nœuds Windows par appareil physique, puis lit la batterie.</summary>
class DeviceScanner
{
    static readonly PropKey Desc = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    static readonly PropKey Class = Desc with { Pid = 9 };
    static readonly PropKey Friendly = Desc with { Pid = 14 };
    static readonly PropKey Container = new(new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    static readonly PropKey BusName = new(new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);
    static readonly PropKey BtConnected = new(new("83da6326-97a6-4088-9453-a1923f573b29"), 15);
    static readonly PropKey BtBattery = new(new("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);
    static readonly Guid Computer = new("00000000-0000-0000-ffff-ffffffffffff");

    record Node(string Id, uint Handle, string Class);

    // Derniers appareils Logitech vus derrière un récepteur : une souris en veille ne répond plus.
    readonly Dictionary<string, Device> lastWireless = new();

    // Dernière réponse du service Flydigi, muet tant que l'app Space Station est ouverte.
    readonly ConcurrentDictionary<string, Device> lastFlydigi = new();

    public List<Device> Scan()
    {
        const string outputPrefix = @"SWD\MMDEVAPI\";
        var groups = new Dictionary<Guid, List<Node>>();
        var outputs = new List<(string Id, string Name, Guid Container)>();
        foreach (var id in Native.PresentDevices())
        {
            if (Native.Locate(id) is not { } h || Native.Property(h, Container) is not { Length: 16 } c) continue;
            var container = new Guid(c);
            // Le profil « mains libres » d'un casque Bluetooth dégraderait le son : on l'ignore.
            if (id.StartsWith(outputPrefix + "{0.0.0.", StringComparison.OrdinalIgnoreCase) && Native.Text(h, Friendly) is { } output && !output.Contains("Hands-Free"))
                outputs.Add((id[outputPrefix.Length..], output, container));
            if (container == Computer || container == Guid.Empty) continue;
            if (!groups.TryGetValue(container, out var list)) groups[container] = list = new();
            list.Add(new(id, h, Native.Text(h, Class) ?? ""));
        }

        var devices = groups.AsParallel().SelectMany(g => ReadGroup(g.Key.ToString(), g.Value)).ToList();
        foreach (var gone in lastFlydigi.Keys.Except(devices.Select(d => d.Id))) lastFlydigi.TryRemove(gone, out _);
        // Une souris sans fil branchée en charge apparaît aussi en USB : on masque son double en veille.
        devices.RemoveAll(d => d.Asleep && devices.Any(o => !o.Asleep && o.Name == d.Name));
        foreach (var o in outputs) AddOutput(devices, o.Id, o.Name, o.Container.ToString());
        devices.AddRange(Native.Monitors().Select(m => new Device(m.Path, m.Name.Length > 0 ? m.Name : "Écran", Kind.Monitor, Plug(m.Technology), null)));
        return devices.OrderBy(d => d.Battery is null).ThenBy(d => d.Name).ThenBy(d => d.Id).ToList();
    }

    // Un casque a déjà sa ligne. Des enceintes branchées en jack sont invisibles pour Windows, qui ne connaît que la sortie.
    static void AddOutput(List<Device> devices, string id, string name, string container)
    {
        int headset = devices.FindIndex(d => d.Kind == Kind.Headset && d.Id.StartsWith(container));
        if (headset >= 0) { devices[headset] = devices[headset] with { Output = id }; return; }
        var (label, card) = SplitOutput(name);
        devices.Add(new(id, label, Kind.Speaker, card is null ? "Sortie audio" : "Sortie audio · " + card, null, Output: id));
    }

    /// <summary>« Haut-parleurs (Realtek(R) Audio) » → « Haut-parleurs » et « Realtek(R) Audio ».</summary>
    public static (string Label, string? Card) SplitOutput(string name) =>
        name.IndexOf(" (") is var i and > 0 && name.EndsWith(')') ? (name[..i], name[(i + 2)..^1]) : (name, null);

    static string Plug(uint technology) => technology switch
    {
        0 => "VGA", 4 => "DVI", 5 => "HDMI", 10 => "DisplayPort", 15 => "Sans fil (Miracast)", 18 => "USB-C",
        6 or 11 or 13 or 0x80000000 => "Intégré", _ => "Écran"
    };

    // Windows écrit « Dev_ » ou « DEV_ » selon les appareils.
    public static bool IsBluetooth(string id) =>
        id.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase);

    IEnumerable<Device> ReadGroup(string id, List<Node> nodes)
    {
        var bt = nodes.Where(n => IsBluetooth(n.Id)).ToList();
        var usb = nodes.FirstOrDefault(n => n.Id.StartsWith(@"USB\") && !n.Id.Contains("&MI_"));
        // Un appareil Bluetooth appairé reste « présent » même éteint : seul ce drapeau dit s'il est connecté.
        bool btConnected = bt.Any(n => Native.Property(n.Handle, BtConnected) is [not 0, ..]);
        if (!btConnected && usb is null) return Array.Empty<Device>();

        var hids = nodes.Where(n => n.Id.StartsWith(@"HID\")).Select(n => Native.Hid(n.Id)).OfType<HidInfo>().ToList();
        var root = btConnected ? bt[0] : usb!;
        var name = (btConnected ? Native.Text(root.Handle, Friendly) : Native.Text(root.Handle, BusName))
            ?? Native.Text(root.Handle, Friendly) ?? Native.Text(root.Handle, Desc) ?? "Appareil inconnu";
        var kind = FindKind(nodes, hids, name);
        if (kind == Kind.Other && !btConnected) return Array.Empty<Device>(); // hubs, contrôleurs internes…

        // Les manettes compatibles Xbox s'annoncent « Controller (Nom) ».
        var busName = name;
        if (name.StartsWith("Controller (") && name.EndsWith(')')) name = name[12..^1];
        if (kind == Kind.Gamepad && name.Contains("Flydigi", StringComparison.OrdinalIgnoreCase))
            return new[] { ReadFlydigi(new Device(id, name, kind, btConnected ? "Bluetooth" : "USB", null), busName) };

        Battery? battery = null;
        if (hids.FirstOrDefault(h => h.Vid == 0x046D && h.UsagePage >= 0xFF00 && h.OutputLen == Logitech.ReportLength) is { } logi)
        {
            if ((logi.Pid & 0xFF00) == 0xC500)
            {
                var wireless = ReadReceiver(id, logi);
                if (wireless.Count > 0) return wireless;
            }
            else if (Logitech.Read(logi, 0xFF) is { } wired) (name, battery) = (wired.Name, wired.Battery);
        }
        else if (hids.FirstOrDefault(h => h.Vid == 0x054C && h.UsagePage == 1 && h.Usage is 4 or 5) is { } pad)
            battery = SonyPad.Read(pad);

        if (btConnected)
            battery ??= nodes.Select(n => Native.Property(n.Handle, BtBattery))
                .Where(b => b is [<= 100, ..]).Select(b => new Battery(b![0], false)).FirstOrDefault();

        return new[] { new Device(id, name, kind, btConnected ? "Bluetooth" : "USB", battery) };
    }

    List<Device> ReadReceiver(string id, HidInfo receiver)
    {
        var found = new List<Device>();
        for (byte slot = 1; slot <= 6; slot++)
        {
            var key = $"{id}:{slot}";
            var device = Logitech.Read(receiver, slot) is { } r ? new Device(key, r.Name, r.Kind, "Sans fil (récepteur USB)", r.Battery) : null;
            lock (lastWireless)
            {
                lastWireless.TryGetValue(key, out var last);
                if (device is null) device = last is null ? null : last with { Asleep = true };
                else lastWireless[key] = device = device with { Battery = device.Battery ?? last?.Battery };
            }
            if (device is not null) found.Add(device);
        }
        return found;
    }

    Device ReadFlydigi(Device device, string busName)
    {
        var pads = Flydigi.Read();
        if (pads is null) return lastFlydigi.GetValueOrDefault(device.Id, device);
        if ((pads.FirstOrDefault(p => p.Name == busName) ?? (pads.Count == 1 ? pads[0] : null)) is not { } pad) return device;
        var battery = Flydigi.ToBattery(pad.Battery);
        return lastFlydigi[device.Id] = device with
        {
            Connection = pad.Cable ? "USB" : "Sans fil (récepteur USB)",
            Battery = battery,
            Note = battery is null ? "en charge" : "relevé à l'allumage"
        };
    }

    static Kind FindKind(List<Node> nodes, List<HidInfo> hids, string name)
    {
        bool Has(params string[] classes) => nodes.Any(n => classes.Contains(n.Class));
        if (Has("XnaComposite", "XboxComposite") || hids.Any(h => h.UsagePage == 1 && h.Usage is 4 or 5)) return Kind.Gamepad;
        if (Has("Camera", "Image")) return Kind.Camera;
        if (Has("MEDIA", "AudioEndpoint"))
            return name.Contains("mic", StringComparison.OrdinalIgnoreCase) ? Kind.Microphone
                : nodes.Any(n => n.Id.StartsWith("BTH")) || name.Contains("head", StringComparison.OrdinalIgnoreCase) ? Kind.Headset : Kind.Audio;
        // Beaucoup de souris exposent aussi un clavier (et inversement) : la première interface donne le vrai type.
        var input = nodes.Where(n => n.Class is "Mouse" or "Keyboard")
            .OrderBy(n => n.Id.IndexOf("&MI_") is var i and >= 0 ? n.Id.Substring(i, 6) : "").FirstOrDefault();
        if (input is not null) return input.Class == "Mouse" ? Kind.Mouse : Kind.Keyboard;
        if (Has("Printer", "PrintQueue")) return Kind.Printer;
        if (Has("DiskDrive")) return Kind.Storage;
        if (Has("WPD")) return Kind.Phone;
        if (Has("Net")) return Kind.Network;
        return Kind.Other;
    }
}

/// <summary>Protocole HID++ 2.0 des appareils Logitech.</summary>
static class Logitech
{
    public const int ReportLength = 20;
    const byte SoftwareId = 0x0B; // distingue nos réponses de celles destinées à G HUB

    public static (string Name, Kind Kind, Battery? Battery)? Read(HidInfo hid, byte slot)
    {
        try
        {
            using var s = Native.OpenHid(hid.Path);
            byte? Feature(ushort id) => Request(s, slot, 0, 0, (byte)(id >> 8), (byte)id) is [> 0 and var index, ..] ? index : null;

            if (Feature(0x0005) is not { } naming || Request(s, slot, naming, 0) is not [var length, ..]) return null;
            var name = "";
            while (name.Length < length && Request(s, slot, naming, 1, (byte)name.Length) is { } part)
            {
                var text = System.Text.Encoding.ASCII.GetString(part).TrimEnd('\0');
                if (text.Length == 0) break;
                name += text;
            }
            if (name.Length == 0) return null;
            name = name[..Math.Min(name.Length, length)];
            var kind = Request(s, slot, naming, 2) switch
            {
                [0, ..] => Kind.Keyboard, [3 or 4 or 5, ..] => Kind.Mouse, [8, ..] => Kind.Headset, [11 or 12, ..] => Kind.Gamepad, _ => Kind.Other
            };

            Battery? battery = null;
            if (Feature(0x1004) is { } unified) battery = ParseLevel(Request(s, slot, unified, 1));
            else if (Feature(0x1000) is { } status) battery = ParseLevel(Request(s, slot, status, 0));
            else if (Feature(0x1001) is { } voltage) battery = ParseVoltage(Request(s, slot, voltage, 0));
            return (name, kind, battery);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static byte[]? Request(FileStream s, byte slot, byte feature, byte function, params byte[] args)
    {
        var report = new byte[ReportLength];
        byte call = (byte)(function << 4 | SoftwareId);
        (report[0], report[1], report[2], report[3]) = (0x11, slot, feature, call);
        args.CopyTo(report, 4);
        using var timeout = new CancellationTokenSource(400);
        try
        {
            s.WriteAsync(report, timeout.Token).AsTask().GetAwaiter().GetResult();
            var answer = new byte[64];
            while (true)
            {
                s.ReadAsync(answer, timeout.Token).AsTask().GetAwaiter().GetResult();
                if (answer[0] != 0x11 || answer[1] != slot) continue;
                if (answer[2] == feature && answer[3] == call) return answer[4..ReportLength];
                if (answer[2] == 0xFF && answer[3] == feature && answer[4] == call) return null;
            }
        }
        catch (OperationCanceledException) { return null; }
    }

    // 0x1004 et 0x1000 partagent le même format utile : [pourcentage, _, état].
    public static Battery? ParseLevel(byte[]? p) => p is [<= 100, _, _, ..] ? new(p[0], p[2] is >= 1 and <= 3) : null;

    static readonly (int Mv, int Percent)[] Curve =
    {
        (3500, 0), (3579, 2), (3646, 5), (3671, 10), (3717, 20), (3751, 30), (3778, 40),
        (3811, 50), (3859, 60), (3922, 70), (3989, 80), (4067, 90), (4186, 100)
    };

    public static Battery? ParseVoltage(byte[]? p)
    {
        if (p is not [_, _, _, ..]) return null;
        int mv = p[0] << 8 | p[1];
        int i = Array.FindIndex(Curve, c => c.Mv >= mv);
        int percent = i < 0 ? 100 : i == 0 ? 0
            : Curve[i - 1].Percent + (mv - Curve[i - 1].Mv) * (Curve[i].Percent - Curve[i - 1].Percent) / (Curve[i].Mv - Curve[i - 1].Mv);
        return new(percent, (p[2] & 0x80) != 0);
    }
}

/// <summary>DualSense, DualSense Edge et DualShock 4.</summary>
static class SonyPad
{
    public static Battery? Read(HidInfo hid)
    {
        bool ds4 = hid.Pid is 0x05C4 or 0x09CC, bluetooth = hid.InputLen > 64;
        if (!ds4 && hid.Pid is not (0x0CE6 or 0x0DF2)) return null;
        try
        {
            using var s = Native.OpenHid(hid.Path);
            using var timeout = new CancellationTokenSource(1500);
            var report = new byte[hid.InputLen];
            bool asked = false;
            while (true)
            {
                s.ReadAsync(report, timeout.Token).AsTask().GetAwaiter().GetResult();
                if (Parse(report, ds4, bluetooth) is { } battery) return battery;
                if (!bluetooth || asked) continue;
                // En Bluetooth, la manette n'envoie la batterie qu'après lecture de son étalonnage.
                var feature = new byte[hid.FeatureLen];
                feature[0] = (byte)(ds4 ? 0x02 : 0x05);
                Native.HidD_GetFeature(s.SafeFileHandle, feature, feature.Length);
                asked = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { return null; }
    }

    public static Battery? Parse(byte[] r, bool ds4, bool bluetooth)
    {
        int id = !bluetooth ? 0x01 : ds4 ? 0x11 : 0x31;
        int offset = ds4 ? (bluetooth ? 32 : 30) : (bluetooth ? 54 : 53);
        if (r.Length <= offset || r[0] != id) return null;
        int level = r[offset] & 0x0F, state = r[offset] >> 4;
        if (ds4)
        {
            bool cable = (state & 1) != 0;
            return new(Math.Min(100, level >= 10 ? 100 : level * 10 + 5), cable && level <= 10);
        }
        return state switch
        {
            0 or 1 => new(Math.Min(100, level * 10 + 5), state == 1),
            2 => new(100, false),
            _ => null // erreur de charge ou de température
        };
    }
}
