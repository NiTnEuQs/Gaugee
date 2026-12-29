import SwiftUI

/// Un agent Claude Code au travail, ou arrêté en attendant l'utilisateur.
struct Agent: Equatable, Identifiable {
    var id, name, details: String
    var waiting: Bool

    var color: Color { AppModel.color(for: waiting ? 21 : 100) }
    var shortName: String { name.count > 20 ? name.prefix(19) + "…" : name }
}

/// Agents Claude Code de ce Mac, demandés à « claude agents --json », la commande qu'Anthropic prévoit pour cet usage.
/// Elle n'entame pas le quota et ne modifie aucun réglage de Claude Code.
enum Agents {
    /// Les agents, et l'état à afficher dans la fenêtre.
    static func read() -> ([Agent], String) {
        guard let exe = Subscriptions.find("claude") else { return ([], "Claude Code n'est pas installé sur ce Mac.") }
        guard let found = try? parse(Subscriptions.run(exe, ["agents", "--json"], marker: nil)) else {
            return ([], "Lecture impossible : mettez Claude Code à jour s'il est ancien.")
        }
        return (found, summary(found))
    }

    /// Garde les agents au travail et ceux qui attendent l'utilisateur, ces derniers en tête.
    static func parse(_ json: String) throws -> [Agent] {
        guard let list = try JSONSerialization.jsonObject(with: Data(json.utf8)) as? [[String: Any]] else { throw Subscriptions.NoAnswer() }
        let agents = list.compactMap(toAgent)
        return agents.filter(\.waiting) + agents.filter { !$0.waiting }
    }

    private static func toAgent(_ e: [String: Any]) -> Agent? {
        func text(_ key: String) -> String? { (e[key] as? String).flatMap { $0.isEmpty ? nil : $0 } }
        // « status » décrit le processus en cours, « state » la tâche de fond, qui peut continuer entre deux processus.
        let status = text("status"), state = text("state")
        let waiting = status == "waiting" || (status != "busy" && state == "blocked")
        guard waiting || status == "busy" || state == "working" else { return nil }
        let folder = text("cwd")?.split(whereSeparator: { $0 == "/" || $0 == "\\" }).last.map(String.init)
        let name = text("name") ?? folder ?? "Claude Code"
        let doing: String
        switch text("waitingFor") {
        case _ where !waiting: doing = "au travail"
        case "permission prompt": doing = "attend votre autorisation"
        case "input needed": doing = "attend votre réponse"
        default: doing = "vous attend"
        }
        let id = text("sessionId") ?? text("id") ?? (e["pid"] as? NSNumber)?.stringValue ?? name
        return Agent(id: id, name: name, details: ["Claude Code", doing, folder == name ? nil : folder].compactMap { $0 }.joined(separator: " · "), waiting: waiting)
    }

    static func summary(_ agents: [Agent]) -> String {
        let waiting = agents.filter(\.waiting).count, working = agents.count - waiting
        var parts: [String] = []
        if working > 0 { parts.append(working == 1 ? "1 agent au travail" : "\(working) agents au travail") }
        if waiting > 0 { parts.append(waiting == 1 ? "1 agent vous attend" : "\(waiting) agents vous attendent") }
        return parts.isEmpty ? "Aucun agent au travail." : parts.joined(separator: ", ") + "."
    }

    /// Au plus 4 éléments dans l'indicateur ; au-delà, le dernier compte ceux qui manquent.
    static func shorten(_ agents: [Agent]) -> [Agent] {
        agents.count <= 4 ? agents
            : agents.prefix(3) + [Agent(id: "more", name: "+\(agents.count - 3)", details: "", waiting: agents.dropFirst(3).contains(where: \.waiting))]
    }
}
