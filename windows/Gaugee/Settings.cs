using System.IO;
using System.Text.Json;

namespace Gaugee;

class Settings
{
    public bool OverlayEnabled { get; set; } = true;
    public bool Agents { get; set; } = true;         // agents Claude Code dans l'indicateur et le volet
    public bool AutoUpdate { get; set; }             // installe seul les nouvelles versions
    public string? UpdateTried { get; set; }         // dernière version dont l'installation a été lancée, pour ne pas la relancer en boucle
    public string? Screen { get; set; }              // null = écran principal
    public int Position { get; set; } = 2;           // grille 3×3, 2 = en haut à droite
    public double? X { get; set; }                   // emplacement choisi à la souris, de 0 (gauche/haut) à 1 (droite/bas) ; null = grille
    public double? Y { get; set; }
    public int Margin { get; set; } = 8;             // écart avec les bords de l'écran, en pixels
    public bool Vertical { get; set; }               // appareils empilés plutôt que côte à côte
    public double Opacity { get; set; } = 0.9;
    public bool Names { get; set; } = true;          // nom des appareils à côté de leur icône, dans l'indicateur
    public int NameWidth { get; set; } = 100;        // au-delà, le nom finit par « … » ; en pixels
    public List<string> Order { get; set; } = new();     // ordre choisi ; les appareils inconnus vont à la fin
    public HashSet<string> Hidden { get; set; } = new(); // appareils décochés
    public HashSet<string> Awake { get; set; } = new();  // sorties audio à garder éveillées
    public Dictionary<string, int> AwakeLevels { get; set; } = new(); // force du son anti-veille, en %
    public HashSet<string> HighTone { get; set; } = new(); // sorties où ce son est aigu plutôt que grave
    public HashSet<string> Volumes { get; set; } = new(); // jauges affichées sur demande : volumes et abonnements

    public int AwakeLevel(string output) => Math.Clamp(AwakeLevels.GetValueOrDefault(output, 10), 2, 40);

    public (double X, double Y) Anchor() => (X ?? Position % 3 / 2.0, Y ?? Position / 3 / 2.0);

    /// <summary>Case de la grille qui correspond à l'emplacement, ou -1.</summary>
    public int Cell() => Anchor() is (0 or 0.5 or 1, 0 or 0.5 or 1) and var (x, y) ? (int)(y * 6 + x * 2) : -1;

    public event Action? Changed;

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Gaugee", "settings.json");

    // Réglages de l'app quand elle s'appelait Pereeph, repris au premier lancement.
    static readonly string FormerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pereeph", "settings.json");

    public static Settings Load()
    {
        try { return Parse(File.ReadAllText(File.Exists(FilePath) ? FilePath : FormerPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static Settings Parse(string json)
    {
        var s = JsonSerializer.Deserialize<Settings>(json) ?? new();
        s.Position = Math.Clamp(s.Position, 0, 8);
        s.X = s.X is { } x ? Math.Clamp(x, 0, 1) : null;
        s.Y = s.Y is { } y ? Math.Clamp(y, 0, 1) : null;
        s.Margin = Math.Clamp(s.Margin, 0, 60);
        s.Opacity = Math.Clamp(s.Opacity, 0.2, 1);
        s.NameWidth = Math.Clamp(s.NameWidth, 40, 300);
        s.Hidden ??= new();
        s.Order ??= new();
        s.Awake ??= new();
        s.Volumes ??= new();
        s.AwakeLevels ??= new();
        s.HighTone ??= new();
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // réglages gardés en mémoire
        Changed?.Invoke();
    }
}
