using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Gaugee;

/// <summary>Une version plus récente que celle-ci.</summary>
/// <param name="Url">Installateur ; null si la publication n'en a pas, ou pas d'empreinte pour le vérifier.</param>
record Update(string Version, string? Url, string? Sha256, string Page);

/// <summary>Mises à jour publiées sur GitHub. Les brouillons et les préversions sont ignorés par « releases/latest ».</summary>
static class Updates
{
    // GAUGEE_UPDATE_URL : autre source, pour les tests automatiques.
    static readonly string Source = Environment.GetEnvironmentVariable("GAUGEE_UPDATE_URL") ?? "https://api.github.com/repos/NiTnEuQs/Gaugee/releases/latest";
    static readonly string Folder = Path.Combine(Path.GetTempPath(), "Gaugee-update");
    static readonly HttpClient http = CreateClient();

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) }; // jusqu'aux en-têtes seulement, pour le téléchargement
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Gaugee"); // exigé par GitHub
        return client;
    }

    public static bool IsFailure(Exception e) => e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException
        or JsonException or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception;

    public static async Task<Update?> Check(string current)
    {
        using var response = await http.GetAsync(Source);
        if (response.StatusCode == HttpStatusCode.NotFound) return null; // rien n'est encore publié
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(), current);
    }

    public static Update? Parse(string json, string current)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        var version = release.GetProperty("tag_name").GetString()!.TrimStart('v');
        if (!IsNewer(version, current)) return null;
        string? url = null, sha256 = null;
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
            if (asset.GetProperty("name").GetString() == $"Gaugee-Setup-{version}.exe"
                && asset.TryGetProperty("digest", out var digest) && digest.GetString() is { } d && d.StartsWith("sha256:"))
                (url, sha256) = (asset.GetProperty("browser_download_url").GetString(), d["sha256:".Length..]);
        return new(version, url, sha256, release.GetProperty("html_url").GetString()!);
    }

    public static bool IsNewer(string version, string current) =>
        Version.TryParse(version, out var a) && Version.TryParse(current, out var b) && Full(a) > Full(b);

    // Pour .NET, 1.5 est plus ancien que 1.5.0.
    static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>État à afficher dans la fenêtre.</summary>
    /// <param name="tried">Dernière version dont l'installation a été lancée.</param>
    public static string Status(Update? update, bool auto, string? tried) =>
        update is null ? "Gaugee est à jour."
        : update.Version == tried ? $"La version {update.Version} n'a pas pu s'installer. Vous pouvez réessayer."
        : $"La version {update.Version} est disponible." + (auto && update.Url is not null ? " Elle s'installera à la fermeture de cette fenêtre." : "");

    /// <summary>Télécharge l'installateur et vérifie son empreinte ; un fichier déjà téléchargé est repris.</summary>
    public static async Task<string> Download(Update update)
    {
        var file = Path.Combine(Folder, "Gaugee-Setup.exe");
        if (Matches(file, update.Sha256!)) return file;
        Clean();
        Directory.CreateDirectory(Folder);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using (var response = await http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token))
        {
            response.EnsureSuccessStatusCode();
            using var target = File.Create(file);
            await response.Content.CopyToAsync(target, limit.Token);
        }
        if (Matches(file, update.Sha256!)) return file;
        File.Delete(file);
        throw new IOException("le fichier téléchargé est abîmé.");
    }

    static bool Matches(string file, string sha256)
    {
        if (!File.Exists(file)) return false;
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>L'installateur remplace l'app, puis la relance, même s'il échoue.</summary>
    public static void Launch(string setup, bool tray) =>
        Process.Start(new ProcessStartInfo(setup, "/S /restart" + (tray ? " /tray" : "")) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })!.Dispose();

    public static void Clean()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // l'installateur se termine : retiré à la prochaine vérification
    }
}
