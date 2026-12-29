using System.IO;
using System.Text.Json;
using System.Windows.Media;

namespace Gaugee;

/// <summary>Un agent Claude Code au travail, ou arrêté en attendant l'utilisateur.</summary>
record Agent(string Id, string Name, string Details, bool Waiting)
{
    public Brush Color => Waiting ? DeviceRow.ColorFor(21) : DeviceRow.ColorFor(100);
}

/// <summary>
/// Agents Claude Code de cet ordinateur, demandés à « claude agents --json », la commande qu'Anthropic prévoit pour cet usage.
/// Elle n'entame pas le quota et ne modifie aucun réglage de Claude Code.
/// </summary>
static class Agents
{
    /// <param name="Status">État à afficher dans la fenêtre.</param>
    public record Reading(List<Agent> Found, string Status);

    public static Reading Read()
    {
        if (Subscriptions.FindTool("claude") is not { } exe) return new(new(), "Claude Code n'est pas installé sur cet ordinateur.");
        try
        {
            var found = Parse(Subscriptions.Run(exe, "agents --json", null));
            return new(found, Summary(found));
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException)
        {
            return new(new(), "Lecture impossible : mettez Claude Code à jour s'il est ancien.");
        }
    }

    /// <summary>Garde les agents au travail et ceux qui attendent l'utilisateur, ces derniers en tête.</summary>
    public static List<Agent> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray().Select(ToAgent).OfType<Agent>().OrderByDescending(a => a.Waiting).ToList();
    }

    static Agent? ToAgent(JsonElement e)
    {
        string? Text(string key) => e.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;
        // « status » décrit le processus en cours, « state » la tâche de fond, qui peut continuer entre deux processus.
        var (status, state) = (Text("status"), Text("state"));
        bool waiting = status == "waiting" || status != "busy" && state == "blocked";
        if (!waiting && status != "busy" && state != "working") return null;
        var folder = Text("cwd")?.TrimEnd('\\', '/').Split('\\', '/')[^1];
        var name = Text("name") is { Length: > 0 } n ? n : folder is { Length: > 0 } ? folder : "Claude Code";
        var doing = !waiting ? "au travail" : Text("waitingFor") switch
        {
            "permission prompt" => "attend votre autorisation",
            "input needed" => "attend votre réponse",
            _ => "vous attend"
        };
        return new(Text("sessionId") ?? Text("id") ?? Text("pid") ?? name, name, $"Claude Code · {doing}" + (folder is { Length: > 0 } && folder != name ? $" · {folder}" : ""), waiting);
    }

    public static string Summary(List<Agent> agents)
    {
        int waiting = agents.Count(a => a.Waiting), working = agents.Count - waiting;
        var parts = new List<string>();
        if (working > 0) parts.Add(working == 1 ? "1 agent au travail" : $"{working} agents au travail");
        if (waiting > 0) parts.Add(waiting == 1 ? "1 agent vous attend" : $"{waiting} agents vous attendent");
        return parts.Count == 0 ? "Aucun agent au travail." : string.Join(", ", parts) + ".";
    }

    /// <summary>Au plus 4 éléments dans l'indicateur ; au-delà, le dernier compte ceux qui manquent.</summary>
    public static List<Agent> Shorten(List<Agent> agents) => agents.Count <= 4 ? agents
        : agents.Take(3).Append(new("more", $"+{agents.Count - 3}", "", agents.Skip(3).Any(a => a.Waiting))).ToList();
}
