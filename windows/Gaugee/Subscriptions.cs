using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Gaugee;

/// <summary>Part déjà utilisée d'un abonnement sur une période (5 heures, une semaine…).</summary>
record Quota(int Minutes, int Percent, DateTimeOffset? Reset);

/// <summary>
/// Utilisation des abonnements IA, demandée aux outils officiels en ligne de commande :
/// ils gèrent eux-mêmes la connexion, Gaugee ne voit ni mot de passe ni jeton. Aucune de ces demandes n'entame le quota.
/// </summary>
static class Subscriptions
{
    const int Hour = 60, Week = 7 * 24 * 60;
    static readonly CultureInfo French = new("fr-FR");

    /// <param name="Installer">Script d'installation officiel de l'éditeur.</param>
    /// <param name="Login">Arguments qui ouvrent la page de connexion dans le navigateur.</param>
    record Service(string Id, string Name, string Installer, string Login, Func<string, List<Quota>> Read);

    class Unavailable : Exception
    {
        public readonly bool SignIn;
        public Unavailable(string message, bool signIn = false) : base(message) => SignIn = signIn;
    }

    static readonly Service[] Services =
    {
        new("claude", "Claude", "https://claude.ai/install.ps1", "auth login", exe => ParseClaude(Ask(exe, "-p --input-format stream-json --output-format stream-json --verbose --no-session-persistence --strict-mcp-config --setting-sources \"\"", "control_response",
            """{"type":"control_request","request_id":"gaugee","request":{"subtype":"get_usage","skip_behaviors":true}}"""))),
        new("codex", "ChatGPT", "https://chatgpt.com/codex/install.ps1", "login", exe => ParseCodex(Ask(exe, "app-server", "\"id\":1",
            """{"method":"initialize","id":0,"params":{"clientInfo":{"name":"gaugee","title":"Gaugee","version":"VERSION"}}}""".Replace("VERSION", App.Version),
            """{"method":"initialized","params":{}}""",
            """{"method":"account/rateLimits/read","id":1}"""))),
        new("grok", "Grok", "https://x.ai/cli/unified/install.ps1", "login", exe => ParseGrok(Ask(exe, "usage --json"))),
        new("muse", "Muse Code", "https://dev.meta.ai/install.ps1", "", exe =>
        {
            // Une version trop ancienne prendrait « usage » pour une question à poser au modèle.
            if (!Run(exe, "--help", null).Split('\n').Any(l => l.TrimStart().StartsWith("usage ") && l.StartsWith(' '))) throw new Unavailable("Mettez Muse Code à jour (1.4.13 ou plus)");
            return ParseMuse(Ask(exe, "usage --json"));
        })
    };

    /// <summary>Une ligne par période, ou une seule ligne sans jauge si le service n'est pas connecté.</summary>
    public static List<Device> Read()
    {
        var folders = Folders();
        return Services.AsParallel().AsOrdered().SelectMany(s => ToRows(s, Find(s.Id, folders))).ToList();
    }

    /// <summary>Site qui fournit l'outil à installer, ou null s'il est déjà là.</summary>
    public static string? MissingFrom(string id) => Find(id, Folders()) is null ? new Uri(Services.First(s => s.Id == id).Installer).Host : null;

    /// <summary>Installe l'outil s'il manque, puis ouvre la connexion dans le navigateur ; rend la main quand c'est fini. Faux si l'installation a échoué.</summary>
    public static bool SignIn(string id)
    {
        var service = Services.First(s => s.Id == id);
        if (Find(id, Folders()) is null) Show("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"irm {service.Installer} | iex\"");
        if (Find(id, Folders()) is not { } exe) return false;
        Show(exe, service.Login);
        return true;
    }

    // Fenêtre visible : elle montre l'avancement, et certains outils y demandent un code quand le navigateur ne répond pas.
    static void Show(string exe, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })!;
        process.WaitForExit();
    }

    static IEnumerable<Device> ToRows(Service service, string? exe)
    {
        if (exe is null) return new[] { new Device(service.Id, service.Name, Kind.Subscription, "Non connecté", null, SignIn: true) };
        string problem;
        bool signIn = false;
        try
        {
            var quotas = service.Read(exe);
            if (quotas.Count > 0) return quotas.Select(q => ToRow(service.Id, service.Name, q, DateTimeOffset.Now));
            problem = "Aucune limite communiquée pour l'instant";
        }
        catch (Unavailable e) { (problem, signIn) = (e.Message, e.SignIn); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            problem = "Lecture impossible pour l'instant";
        }
        return new[] { new Device(service.Id, service.Name, Kind.Subscription, problem, null, SignIn: signIn) };
    }

    public static Device ToRow(string id, string name, Quota q, DateTimeOffset now)
    {
        bool days = q.Minutes >= 24 * Hour;
        int count = q.Minutes / (days ? 24 * Hour : Hour);
        var period = q.Minutes == Week ? "Semaine" : days ? $"{count} jours" : $"{count} heures";
        // Arrondi à la minute : le serveur donne parfois 17:59:59 pour 18:00.
        var reset = q.Reset?.AddSeconds(30).ToLocalTime();
        var note = reset is not { } r ? null : "remise à zéro " + (r.Date == now.ToLocalTime().Date ? r.ToString("'à' HH:mm", French) : r.ToString("dddd d 'à' HH:mm", French));
        return new($"{id}:{q.Minutes}", name, Kind.Subscription, period, new(q.Percent, false), Note: note, Label: $"{name.Split(' ')[0]} {count}{(days ? "j" : "h")}");
    }

    // ---- Réponses ----

    public static List<Quota> ParseClaude(JsonElement e)
    {
        var usage = e.GetProperty("response").GetProperty("response");
        if (!usage.GetProperty("rate_limits_available").GetBoolean()) throw Child(usage, "subscription_type") is null ? new Unavailable("Non connecté", true) : new Unavailable("Cet abonnement ne communique pas ses limites");
        var found = new List<Quota>();
        foreach (var (key, minutes) in new[] { ("five_hour", 5 * Hour), ("seven_day", Week) })
            if (Child(usage, "rate_limits") is { } limits && Child(limits, key) is { } w && Child(w, "utilization") is { } used)
                found.Add(new(minutes, Percent(used), Date(w, "resets_at")));
        return found;
    }

    public static List<Quota> ParseCodex(JsonElement e)
    {
        if (Child(e, "result") is not { } result) throw new Unavailable("Non connecté ou service injoignable", true);
        var limits = result.GetProperty("rateLimits");
        var found = new List<Quota>();
        foreach (var key in new[] { "primary", "secondary" })
            if (Child(limits, key) is { } w)
                found.Add(new(Child(w, "windowDurationMins")?.GetInt32() ?? (key == "primary" ? 5 * Hour : Week), Percent(w.GetProperty("usedPercent")),
                    Child(w, "resetsAt") is { } at ? DateTimeOffset.FromUnixTimeSeconds(at.GetInt64()) : null));
        return found;
    }

    public static List<Quota> ParseGrok(JsonElement e)
    {
        if (Child(e, "status")?.GetString() != "ok" || Child(e, "usedPercent") is not { } used) throw new Unavailable("Non connecté ou service injoignable", true);
        bool month = Child(e, "period")?.GetString() is { } p && p.StartsWith("month", StringComparison.OrdinalIgnoreCase);
        return new() { new(month ? 30 * 24 * Hour : Week, Percent(used), Date(e, "resetsAt")) };
    }

    public static List<Quota> ParseMuse(JsonElement e)
    {
        if (Child(e, "allowance") is not { } allowance)
            throw Child(e, "reason")?.GetString() == "not_logged_in" ? new Unavailable("Non connecté", true) : new Unavailable("Aucune limite communiquée pour l'instant");
        var found = new List<Quota>();
        foreach (var (key, minutes) in new[] { ("window", 5 * Hour), ("weekly", Week) })
            if (Child(allowance, key) is { } w)
                found.Add(new(Child(w, "windowDurationMins")?.GetInt32() ?? minutes, Percent(w.GetProperty("usedPercent")),
                    Child(w, "resetsAtMs") is { } at ? DateTimeOffset.FromUnixTimeMilliseconds((long)at.GetDouble()) : null));
        return found;
    }

    static JsonElement? Child(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var c) && c.ValueKind != JsonValueKind.Null ? c : null;

    static int Percent(JsonElement e) => (int)Math.Round(Math.Clamp(e.GetDouble(), 0, 100));

    static DateTimeOffset? Date(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Child(e, name)?.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    // ---- Outils ----

    // Le PATH est relu dans le registre : un outil installé après le lancement de Gaugee est trouvé sans redémarrer.
    static string[] Folders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) + ";" + Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine);
        return path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(home, ".local", "bin"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
            .Where(Path.IsPathFullyQualified).Distinct().ToArray();
    }

    public static string? FindTool(string name) => Find(name, Folders());

    static string? Find(string name, string[] folders) =>
        folders.SelectMany(f => new[] { Path.Combine(f, name + ".exe"), Path.Combine(f, name + ".cmd") }).FirstOrDefault(File.Exists);

    static JsonElement Ask(string exe, string arguments, string? marker = null, params string[] messages) =>
        JsonDocument.Parse(Run(exe, arguments, marker, messages)).RootElement;

    /// <summary>Lance l'outil sans fenêtre ; rend la première ligne qui contient le repère, ou toute la sortie sans repère.</summary>
    public static string Run(string exe, string arguments, string? marker, params string[] messages)
    {
        var start = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        (start.Environment["NO_COLOR"], start.Environment["MUSE_NO_AUTO_UPDATE"], start.Environment["MUSE_LOGIN"]) = ("1", "1", "0");
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { }; // vidé pour ne pas bloquer l'outil
        process.BeginErrorReadLine();
        var reading = Task.Run(() =>
        {
            foreach (var m in messages) process.StandardInput.WriteLine(m);
            process.StandardInput.Flush();
            if (marker is null) { process.StandardInput.Close(); return process.StandardOutput.ReadToEnd(); }
            while (process.StandardOutput.ReadLine() is { } line) if (line.Contains(marker)) return line;
            return "";
        });
        try
        {
            if (!reading.Wait(TimeSpan.FromSeconds(20))) throw new IOException("Pas de réponse.");
            return reading.Result;
        }
        catch (AggregateException e) { throw new IOException(e.InnerException!.Message); }
        finally
        {
            try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { } // déjà terminé
            _ = reading.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
