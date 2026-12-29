import AppKit
import CryptoKit

/// Une version plus récente que celle-ci.
struct Update: Equatable {
    var version: String
    var url: URL?           // image disque ; nil si la publication n'en a pas, ou pas d'empreinte pour la vérifier
    var sha256: String?
    var page: URL
}

/// Mises à jour publiées sur GitHub. Les brouillons et les préversions sont ignorés par « releases/latest ».
enum Updates {
    struct Failure: LocalizedError { let errorDescription: String? }

    // GAUGEE_UPDATE_URL : autre source, pour les tests automatiques.
    private static let source = URL(string: ProcessInfo.processInfo.environment["GAUGEE_UPDATE_URL"] ?? "https://api.github.com/repos/NiTnEuQs/Gaugee/releases/latest")!

    static func check() async throws -> Update? {
        let (data, response) = try await URLSession.shared.data(for: URLRequest(url: source, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 30))
        if (response as? HTTPURLResponse)?.statusCode == 404 { return nil } // rien n'est encore publié
        try succeeded(response)
        return try parse(data, current: Subscriptions.version)
    }

    private static func succeeded(_ response: URLResponse) throws {
        if let code = (response as? HTTPURLResponse)?.statusCode, code != 200 { throw Failure(errorDescription: "GitHub a répondu \(code).") }
    }

    private struct Release: Decodable {
        struct Asset: Decodable { let name: String, digest: String?, browser_download_url: URL }
        let tag_name: String, html_url: URL, assets: [Asset]
    }

    static func parse(_ data: Data, current: String) throws -> Update? {
        let release = try JSONDecoder().decode(Release.self, from: data)
        let version = release.tag_name.hasPrefix("v") ? String(release.tag_name.dropFirst()) : release.tag_name
        guard isNewer(version, than: current) else { return nil }
        let prefix = "sha256:"
        let asset = release.assets.first { $0.name == "Gaugee-\(version).dmg" && $0.digest?.hasPrefix(prefix) == true }
        return Update(version: version, url: asset?.browser_download_url, sha256: asset?.digest.map { String($0.dropFirst(prefix.count)) }, page: release.html_url)
    }

    static func isNewer(_ version: String, than current: String) -> Bool {
        func numbers(_ s: String) -> [Int]? {
            let parts = s.split(separator: ".", omittingEmptySubsequences: false).map { Int($0) }
            return parts.contains(nil) ? nil : parts.compactMap { $0 } + Array(repeating: 0, count: max(0, 4 - parts.count))
        }
        guard let a = numbers(version), let b = numbers(current) else { return false }
        return b.lexicographicallyPrecedes(a)
    }

    /// État à afficher dans la fenêtre. « tried » : dernière version dont l'installation a été lancée.
    static func status(_ update: Update?, auto: Bool, tried: String?) -> String {
        guard let update else { return "Gaugee est à jour." }
        if update.version == tried { return "La version \(update.version) n'a pas pu s'installer. Vous pouvez réessayer." }
        return "La version \(update.version) est disponible." + (auto && update.url != nil ? " Elle s'installera à la fermeture de cette fenêtre." : "")
    }

    /// Télécharge l'image disque et vérifie son empreinte.
    static func download(_ update: Update) async throws -> Data {
        guard let url = update.url else { throw Failure(errorDescription: "aucun fichier à télécharger.") }
        let (data, response) = try await URLSession.shared.data(from: url) // moins de 1 Mo
        try succeeded(response)
        guard SHA256.hash(data: data).map({ String(format: "%02x", $0) }).joined() == update.sha256?.lowercased() else {
            throw Failure(errorDescription: "le fichier téléchargé est abîmé.")
        }
        return data
    }

    /// Remplace l'app en place. L'ancienne n'est retirée qu'une fois la nouvelle copiée et vérifiée.
    static func replace(with image: Data) async throws {
        let files = FileManager.default, app = Bundle.main.bundleURL
        guard app.pathExtension == "app", files.isWritableFile(atPath: app.deletingLastPathComponent().path) else {
            throw Failure(errorDescription: "Gaugee ne peut pas modifier son dossier. Glissez l'app dans Applications, puis réessayez.")
        }
        let work = try files.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: app, create: true)
        defer { try? files.removeItem(at: work) }
        let dmg = work.appendingPathComponent("Gaugee.dmg"), mount = work.appendingPathComponent("dmg"), next = work.appendingPathComponent("Gaugee.app")
        try image.write(to: dmg)
        try run("/usr/bin/hdiutil", ["attach", dmg.path, "-mountpoint", mount.path, "-nobrowse", "-readonly", "-quiet"])
        defer { try? run("/usr/bin/hdiutil", ["detach", mount.path, "-force", "-quiet"]) }
        try run("/usr/bin/ditto", [mount.appendingPathComponent("Gaugee.app").path, next.path])
        try run("/usr/bin/codesign", ["--verify", "--strict", next.path])
        guard Bundle(url: next)?.bundleIdentifier == Bundle.main.bundleIdentifier else { throw Failure(errorDescription: "le fichier téléchargé n'est pas Gaugee.") }
        _ = try files.replaceItemAt(app, withItemAt: next)
    }

    private static func run(_ exe: String, _ arguments: [String]) throws {
        let process = Process()
        (process.executableURL, process.arguments) = (URL(fileURLWithPath: exe), arguments)
        (process.standardInput, process.standardOutput, process.standardError) = (FileHandle.nullDevice, FileHandle.nullDevice, FileHandle.nullDevice)
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw Failure(errorDescription: "\((exe as NSString).lastPathComponent) a échoué (\(process.terminationStatus)).") }
    }

    /// Ferme Gaugee ; un petit script attend sa fin, puis ouvre la nouvelle version.
    @MainActor
    static func relaunch(tray: Bool) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", "while kill -0 $0 2>/dev/null; do sleep 0.2; done; app=$1; shift; exec open \"$app\" --args \"$@\"",
                             String(ProcessInfo.processInfo.processIdentifier), Bundle.main.bundlePath] + (tray ? ["--tray"] : [])
        try process.run()
        NSApp.terminate(nil)
    }
}
