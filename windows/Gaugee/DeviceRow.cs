using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace Gaugee;

/// <summary>Un appareil, ou une période d'abonnement, tel qu'affiché dans la fenêtre, le volet et l'indicateur.</summary>
class DeviceRow : INotifyPropertyChanged
{
    static readonly Brush Green = Frozen(0x2E, 0xB8, 0x72), Amber = Frozen(0xF0, 0xA0, 0x30), Red = Frozen(0xE8, 0x4B, 0x4B),
        Blue = Frozen(0x4D, 0xA3, 0xF0), Gray = Frozen(0x9A, 0x9A, 0xA0);
    readonly Settings settings;

    public DeviceRow(Device device, Settings settings) => (Device, this.settings) = (device, settings);

    public Device Device { get; }
    public string Name => Device.Name;
    public bool IsSound => Device.Battery is null && Device.Output is not null;
    public Visibility SignInVisibility => Device.SignIn ? Visibility.Visible : Visibility.Collapsed;
    public string SignInLabel => $"Se connecter à {Name}";
    public bool IsQuota => Device.Kind == Kind.Subscription;
    // Dans l'indicateur ; un abonnement y a déjà un nom court à la place de l'icône.
    public Visibility NameVisibility => settings.Names && !IsQuota ? Visibility.Visible : Visibility.Collapsed;
    public double NameWidth => settings.NameWidth;
    public int? Percent => Device.Battery?.Percent ?? Volume?.Percent;
    public Visibility GaugeVisibility => Percent is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BatteryTipVisibility => IsSound || IsQuota ? Visibility.Hidden : Visibility.Visible; // garde sa place : les jauges restent alignées
    public Visibility ChargingVisibility => Device.Battery is { Charging: true } ? Visibility.Visible : Visibility.Collapsed;
    public string Details => Device.Connection + (Device.Asleep ? " · en veille" : Device.Battery is { Charging: true } ? " · en charge" : "")
        + (Device.Note is null ? "" : " · " + Device.Note) + (Muted ? " · muet" : "");
    public string PercentText => $"{Percent} %";
    public double Fill => (Percent ?? 0) / 100.0;
    public Brush Color => IsSound ? (Muted ? Gray : Blue) : ColorFor(IsQuota ? 100 - (Percent ?? 0) : Percent ?? 0); // un abonnement montre ce qui est utilisé
    public string CheckLabel => IsSound ? $"Afficher le volume de {Name} dans l'indicateur" : $"Afficher {Device.Label ?? Name} dans l'indicateur";

    public Action<DeviceRow, int>? VolumeRequested { get; init; }
    public void RequestVolume(int percent) => VolumeRequested?.Invoke(this, percent);

    public event PropertyChangedEventHandler? PropertyChanged;
    bool Muted => IsSound && Volume is { Muted: true };
    Volume? volume;

    /// <summary>Volume de la sortie audio, tenu à jour par l'application.</summary>
    public Volume? Volume
    {
        get => volume;
        set
        {
            if (value == volume) return;
            volume = value;
            PropertyChanged?.Invoke(this, new(null)); // null = tout a pu changer
        }
    }

    public string Icon => Muted ? "\uE74F" : Device.Kind switch
    {
        Kind.Mouse => "\uE962", Kind.Keyboard => "\uE92E", Kind.Gamepad => "\uE7FC", Kind.Headset => "\uE7F6",
        Kind.Microphone => "\uE720", Kind.Audio => "\uE7F5", Kind.Camera => "\uE722", Kind.Storage => "\uE88E",
        Kind.Phone => "\uE8EA", Kind.Printer => "\uE749", Kind.Network => "\uE839",
        Kind.Speaker => "\uE7F5", Kind.Monitor => "\uE7F4", Kind.Subscription => "\uE99A", _ => "\uE772"
    };

    bool OnDemand => IsSound || IsQuota;
    string ShownId => IsSound ? Device.Output! : Device.Id;

    public bool Shown
    {
        get => OnDemand ? settings.Volumes.Contains(ShownId) : Device.Battery is not null && !settings.Hidden.Contains(Device.Id);
        set
        {
            // Les batteries sont affichées par défaut, les volumes et les abonnements seulement sur demande.
            var (list, listed) = OnDemand ? (settings.Volumes, value) : (settings.Hidden, !value);
            if (listed) list.Add(ShownId); else list.Remove(ShownId);
            settings.Save();
        }
    }

    public Visibility OutputVisibility => Device.Output is null ? Visibility.Collapsed : Visibility.Visible;
    public string AwakeLabel => $"Empêcher la mise en veille de {Name}";

    public bool KeptAwake
    {
        get => Device.Output is { } id && settings.Awake.Contains(id);
        set
        {
            if (Device.Output is not { } id) return;
            if (value) settings.Awake.Add(id); else settings.Awake.Remove(id);
            settings.Save();
            PropertyChanged?.Invoke(this, new(nameof(LevelVisibility)));
        }
    }

    public Visibility LevelVisibility => KeptAwake ? Visibility.Visible : Visibility.Collapsed;
    public string ToneLabel => $"Type de signal anti-veille de {Name}";

    /// <summary>0 = grave, 1 = aigu : position dans la liste déroulante.</summary>
    public int Tone
    {
        get => Device.Output is { } id && settings.HighTone.Contains(id) ? 1 : 0;
        set
        {
            if (Device.Output is not { } id || value == Tone) return;
            if (value == 1) settings.HighTone.Add(id); else settings.HighTone.Remove(id);
            settings.Save();
        }
    }

    public string LevelLabel => $"Force du signal anti-veille de {Name}";

    public double AwakeLevel
    {
        get => Device.Output is { } id ? settings.AwakeLevel(id) : 0;
        set
        {
            if (Device.Output is not { } id || (int)value == settings.AwakeLevel(id)) return;
            settings.AwakeLevels[id] = (int)value;
            settings.Save();
        }
    }

    public static Brush ColorFor(int percent) => percent > 50 ? Green : percent > 20 ? Amber : Red;

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
