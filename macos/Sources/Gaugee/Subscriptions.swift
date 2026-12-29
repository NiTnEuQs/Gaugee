import AppKit
import Foundation

/// Utilisation des abonnements IA, demandée aux outils officiels en ligne de commande :
/// ils gèrent eux-mêmes la connexion, Gaugee ne voit ni mot de passe ni jeton. Aucune de ces demandes n'entame le quota.
enum Subscriptions {
    static let hour = 60, day = 24 * 60, week = 7 * 24 * 60

    struct Unavailable: Error { let message: String; var signIn = false }
    struct NoAnswer: Error {}

    struct Service {
        let id, name: String
        let installer: String   // script d'installation officiel de l'éditeur
        let shell: String
        let login: String       // arguments qui ouvrent la connexion dans le navigateur
        let read: (String) throws -> [Quota]
    }

    static let services = [
        Service(id: "claude", name: "Claude", installer: "https://claude.ai/install.sh", shell: "bash", login: "auth login") { exe in
            try parseClaude(ask(exe, ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--no-session-persistence", "--strict-mcp-config", "--setting-sources", ""],
                                marker: "control_response", [#"{"type":"control_request","request_id":"gaugee","request":{"subtype":"get_usage","skip_behaviors":true}}"#]))
        },
        Service(id: "codex", name: "ChatGPT", installer: "https://chatgpt.com/codex/install.sh", shell: "sh", login: "login") { exe in
            try parseCodex(ask(exe, ["app-server"], marker: "\"id\":1", [
                #"{"method":"initialize","id":0,"params":{"clientInfo":{"name":"gaugee","title":"Gaugee","version":"\#(version)"}}}"#,
                #"{"method":"initialized","params":{}}"#,
                #"{"method":"account/rateLimits/read","id":1}"#]))
        },
        Service(id: "grok", name: "Grok", installer: "https://x.ai/cli/unified/install.sh", shell: "bash", login: "login") { exe in
            try parseGrok(ask(exe, ["usage", "--json"]))
        },
        Service(id: "muse", name: "Muse Code", installer: "https://dev.meta.ai/install.sh", shell: "bash", login: "login") { exe in
            // Une version trop ancienne prendrait « usage » pour une question à poser au modèle.
            let help = try run(exe, ["--help"], marker: nil)
            guard help.split(separator: "\n").contains(where: { $0.hasPrefix(" ") && $0.trimmingCharacters(in: .whitespaces).hasPrefix("usage ") }) else {
                throw Unavailable(message: "Mettez Muse Code à jour (1.4.13 ou plus)")
            }
            return try parseMuse(ask(exe, ["usage", "--json"]))
        }
    ]

    static var version: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev" }

    /// Une ligne par période, ou une seule ligne sans jauge si le service n'est pas connecté.
    static func read() -> [Device] {
        var rows = [[Device]](repeating: [], count: services.count)
        let lock = NSLock()
        DispatchQueue.concurrentPerform(iterations: services.count) { i in
            let found = toRows(services[i])
            lock.lock(); rows[i] = found; lock.unlock()
        }
        return rows.flatMap { $0 }
    }

    private static func toRows(_ s: Service) -> [Device] {
        func problem(_ text: String, signIn: Bool = false) -> [Device] {
            [Device(id: s.id, name: s.name, kind: .subscription, connection: text, signIn: signIn)]
        }
        guard let exe = find(s.id) else { return problem("Non connecté", signIn: true) }
        do {
            let quotas = try s.read(exe)
            return quotas.isEmpty ? problem("Aucune limite communiquée pour l'instant") : quotas.map { toRow(s.id, s.name, $0, now: Date()) }
        } catch let e as Unavailable { return problem(e.message, signIn: e.signIn) }
        catch { return problem("Lecture impossible pour l'instant") }
    }

    static func toRow(_ id: String, _ name: String, _ q: Quota, now: Date) -> Device {
        let days = q.minutes >= day, count = q.minutes / (days ? day : hour)
        let period = q.minutes == week ? "Semaine" : days ? "\(count) jours" : "\(count) heures"
        let note = q.reset.map { reset -> String in
            let reset = reset.addingTimeInterval(30) // le serveur donne parfois 17:59:59 pour 18:00
            let format = DateFormatter()
            format.locale = Locale(identifier: "fr_FR")
            format.dateFormat = Calendar.current.isDate(reset, inSameDayAs: now) ? "'à' HH:mm" : "EEEE d 'à' HH:mm"
            return "remise à zéro " + format.string(from: reset)
        }
        return Device(id: "\(id):\(q.minutes)", name: name, kind: .subscription, connection: period, battery: Battery(percent: q.percent), note: note,
                      label: "\(name.split(separator: " ")[0]) \(count)\(days ? "j" : "h")")
    }

    // ---- Réponses ----

    static func parseClaude(_ e: [String: Any]) throws -> [Quota] {
        guard let usage = child(child(e, "response"), "response"), let available = usage["rate_limits_available"] as? Bool else { throw NoAnswer() }
        if !available {
            throw usage["subscription_type"] is String ? Unavailable(message: "Cet abonnement ne communique pas ses limites") : Unavailable(message: "Non connecté", signIn: true)
        }
        let limits = child(usage, "rate_limits")
        return [("five_hour", 5 * hour), ("seven_day", week)].compactMap { key, minutes in
            guard let w = child(limits, key), let used = number(w, "utilization") else { return nil }
            return Quota(minutes: minutes, percent: percent(used), reset: date(w["resets_at"]))
        }
    }

    static func parseCodex(_ e: [String: Any]) throws -> [Quota] {
        guard let result = child(e, "result") else { throw Unavailable(message: "Non connecté ou service injoignable", signIn: true) }
        guard let limits = child(result, "rateLimits") else { throw NoAnswer() }
        return [("primary", 5 * hour), ("secondary", week)].compactMap { key, minutes in
            guard let w = child(limits, key), let used = number(w, "usedPercent") else { return nil }
            return Quota(minutes: number(w, "windowDurationMins").map { Int($0) } ?? minutes, percent: percent(used),
                         reset: number(w, "resetsAt").map { Date(timeIntervalSince1970: $0) })
        }
    }

    static func parseGrok(_ e: [String: Any]) throws -> [Quota] {
        guard e["status"] as? String == "ok", let used = number(e, "usedPercent") else { throw Unavailable(message: "Non connecté ou service injoignable", signIn: true) }
        let month = (e["period"] as? String)?.lowercased().hasPrefix("month") ?? false
        return [Quota(minutes: month ? 30 * day : week, percent: percent(used), reset: date(e["resetsAt"]))]
    }

    static func parseMuse(_ e: [String: Any]) throws -> [Quota] {
        guard let allowance = child(e, "allowance") else {
            throw e["reason"] as? String == "not_logged_in" ? Unavailable(message: "Non connecté", signIn: true) : Unavailable(message: "Aucune limite communiquée pour l'instant")
        }
        return [("window", 5 * hour), ("weekly", week)].compactMap { key, minutes in
            guard let w = child(allowance, key), let used = number(w, "usedPercent") else { return nil }
            return Quota(minutes: number(w, "windowDurationMins").map { Int($0) } ?? minutes, percent: percent(used),
                         reset: number(w, "resetsAtMs").map { Date(timeIntervalSince1970: $0 / 1000) })
        }
    }

    private static func child(_ e: [String: Any]?, _ key: String) -> [String: Any]? { e?[key] as? [String: Any] }
    private static func number(_ e: [String: Any], _ key: String) -> Double? { (e[key] as? NSNumber)?.doubleValue }
    private static func percent(_ v: Double) -> Int { Int(min(max(v, 0), 100).rounded()) }

    static func date(_ value: Any?) -> Date? {
        // Les fractions de seconde, de longueur variable, gênent le décodeur de macOS.
        guard let text = (value as? String)?.replacingOccurrences(of: #"\.\d+"#, with: "", options: .regularExpression) else { return nil }
        return ISO8601DateFormatter().date(from: text)
    }

    // ---- Connexion ----

    static func isInstalled(_ id: String) -> Bool { find(id) != nil }
    static func service(_ id: String) -> Service { services.first { $0.id == id }! }

    /// Installe l'outil s'il manque, puis ouvre la connexion, dans une fenêtre du Terminal. Faux si l'outil manque toujours à la fin.
    static func signIn(_ id: String) async throws -> Bool {
        let s = service(id), folder = FileManager.default.temporaryDirectory.appendingPathComponent("gaugee-" + UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let script = folder.appendingPathComponent("Connexion à \(s.name).command"), done = folder.appendingPathComponent("fini")
        try loginScript(s, installed: isInstalled(id), done: done.path).write(to: script, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: script.path)
        guard NSWorkspace.shared.open(script) else { throw NoAnswer() }
        // Le Terminal n'est pas un processus enfant : le script signale sa fin par un fichier.
        for _ in 0..<1800 where !FileManager.default.fileExists(atPath: done.path) { try await Task.sleep(nanoseconds: 1_000_000_000) }
        return isInstalled(id)
    }

    static func loginScript(_ s: Service, installed: Bool, done: String) -> String {
        """
        #!/bin/bash
        trap 'touch "\(done)"' EXIT
        trap 'exit 1' HUP INT TERM
        export PATH="\(folders.joined(separator: ":")):$PATH"
        clear
        \(installed ? "" : "echo \"Installation de l'outil officiel de \(s.name)…\"\ncurl -fsSL \(s.installer) | \(s.shell)\nhash -r")
        if command -v \(s.id) > /dev/null; then
            echo "Connexion à \(s.name) : suivez la page ouverte dans votre navigateur."
            \(s.id) \(s.login)
        fi
        echo "Terminé. Vous pouvez fermer cette fenêtre."

        """
    }

    // ---- Outils ----

    // Une app lancée depuis le Finder ne reçoit pas le PATH du Terminal : on cherche là où ces outils s'installent.
    static let folders: [String] = {
        let home = NSHomeDirectory()
        return [home + "/.local/bin", home + "/.claude/local", home + "/.codex/bin", home + "/.grok/bin", home + "/.npm-global/bin", home + "/.bun/bin", home + "/.volta/bin",
                "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin"]
    }()

    static func find(_ name: String) -> String? {
        folders.map { $0 + "/" + name }.first { FileManager.default.isExecutableFile(atPath: $0) }
    }

    private static func ask(_ exe: String, _ arguments: [String], marker: String? = nil, _ messages: [String] = []) throws -> [String: Any] {
        let answer = try run(exe, arguments, marker: marker, messages)
        guard let json = try JSONSerialization.jsonObject(with: Data(answer.utf8)) as? [String: Any] else { throw NoAnswer() }
        return json
    }

    /// Lance l'outil ; rend la première ligne qui contient le repère, ou toute la sortie sans repère.
    static func run(_ exe: String, _ arguments: [String], marker: String?, _ messages: [String] = [], timeout: TimeInterval = 20) throws -> String {
        let process = Process(), input = Pipe(), output = Pipe()
        process.executableURL = URL(fileURLWithPath: exe)
        process.arguments = arguments
        process.currentDirectoryURL = FileManager.default.temporaryDirectory
        process.environment = ProcessInfo.processInfo.environment.merging(
            ["PATH": folders.joined(separator: ":"), "NO_COLOR": "1", "MUSE_NO_AUTO_UPDATE": "1", "MUSE_LOGIN": "0"]) { $1 }
        (process.standardInput, process.standardOutput, process.standardError) = (input, output, FileHandle.nullDevice)
        try process.run()

        final class Answer { var text: String? } // écrit avant le signal, lu après
        let answer = Answer(), finished = DispatchSemaphore(value: 0)
        DispatchQueue(label: "gaugee.tool").async {
            defer { finished.signal() }
            for m in messages { try? input.fileHandleForWriting.write(contentsOf: Data((m + "\n").utf8)) }
            if marker == nil { try? input.fileHandleForWriting.close() }
            var data = Data(), start = 0
            while case let part = output.fileHandleForReading.availableData, !part.isEmpty {
                data.append(part)
                guard let marker else { continue }
                while let end = data[start...].firstIndex(of: 10) {
                    let line = String(decoding: data[start..<end], as: UTF8.self)
                    start = end + 1
                    if line.contains(marker) { answer.text = line; return }
                }
            }
            if marker == nil { answer.text = String(decoding: data, as: UTF8.self) }
        }
        let answered = finished.wait(timeout: .now() + timeout) == .success
        if process.isRunning {
            process.terminate()
            DispatchQueue.global().asyncAfter(deadline: .now() + 1) { if process.isRunning { kill(process.processIdentifier, SIGKILL) } }
        }
        guard answered, let text = answer.text else { throw NoAnswer() }
        return text
    }
}
