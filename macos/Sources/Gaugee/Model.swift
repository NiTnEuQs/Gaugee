import Foundation

enum Kind { case other, mouse, keyboard, gamepad, headset, microphone, phone, speaker, monitor, subscription }

struct Battery: Equatable { var percent: Int; var charging = false }
struct Volume: Equatable { var percent: Int; var muted = false }

/// Un appareil, ou une période d'abonnement.
struct Device: Equatable, Identifiable {
    var id: String
    var name: String
    var kind: Kind
    var connection: String
    var battery: Battery?
    var asleep = false
    var note: String?
    var output: String?     // identifiant de la sortie audio
    var label: String?      // nom court dans l'indicateur
    var signIn = false

    var isSound: Bool { battery == nil && output != nil }
    var isQuota: Bool { kind == .subscription }
}

/// Part déjà utilisée d'un abonnement sur une période.
struct Quota: Equatable { var minutes: Int; var percent: Int; var reset: Date? }

struct Settings: Codable, Equatable {
    var overlayEnabled = true
    var agents = true               // agents Claude Code dans l'indicateur et le volet
    var autoUpdate = false          // installe seul les nouvelles versions
    var updateTried: String?        // dernière version dont l'installation a été lancée, pour ne pas la relancer en boucle
    var screen: String?             // nil = écran principal
    var x = 1.0                     // de 0 (gauche/haut) à 1 (droite/bas)
    var y = 0.0
    var margin = 8.0
    var vertical = false
    var opacity = 0.9
    var names = true                // nom des appareils à côté de leur icône, dans l'indicateur
    var nameWidth = 100.0           // au-delà, le nom finit par « … » ; en points
    var order: [String] = []
    var hidden: Set<String> = []    // appareils décochés
    var volumes: Set<String> = []   // jauges affichées sur demande : volumes et abonnements
    var awake: Set<String> = []     // sorties audio à garder éveillées
    var awakeLevels: [String: Double] = [:]
    var highTone: Set<String> = []

    init() {}

    // Une clé absente (réglages d'une autre version) garde sa valeur par défaut.
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func read<T: Decodable>(_ key: CodingKeys, _ value: T) -> T { (try? c.decodeIfPresent(T.self, forKey: key)) ?? value }
        overlayEnabled = read(.overlayEnabled, overlayEnabled)
        agents = read(.agents, agents)
        autoUpdate = read(.autoUpdate, autoUpdate)
        updateTried = read(.updateTried, updateTried)
        screen = read(.screen, screen)
        x = min(max(read(.x, x), 0), 1)
        y = min(max(read(.y, y), 0), 1)
        margin = min(max(read(.margin, margin), 0), 60)
        vertical = read(.vertical, vertical)
        opacity = min(max(read(.opacity, opacity), 0.2), 1)
        names = read(.names, names)
        nameWidth = min(max(read(.nameWidth, nameWidth), 40), 300)
        order = read(.order, order)
        hidden = read(.hidden, hidden)
        volumes = read(.volumes, volumes)
        awake = read(.awake, awake)
        awakeLevels = read(.awakeLevels, awakeLevels)
        highTone = read(.highTone, highTone)
    }

    func awakeLevel(_ output: String) -> Double { min(max(awakeLevels[output] ?? 10, 2), 40) }

    /// Case de la grille 3×3, ou nil si l'indicateur a été placé librement.
    var cell: Int? {
        guard [0, 0.5, 1].contains(x), [0, 0.5, 1].contains(y) else { return nil }
        return Int(y * 6 + x * 2)
    }

    static let file = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Gaugee/settings.json")

    static func load() -> Settings {
        (try? JSONDecoder().decode(Settings.self, from: Data(contentsOf: file))) ?? Settings()
    }

    func save() {
        try? FileManager.default.createDirectory(at: Self.file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? JSONEncoder().encode(self).write(to: Self.file, options: .atomic)
    }

    /// Applique le nouvel ordre des appareils visibles sans perdre la place de ceux qui sont débranchés.
    static func merge(order: [String], shown: [String]) -> [String] {
        var next = shown[...]
        var seen = Set<String>()
        let merged = order.filter { seen.insert($0).inserted }.map { shown.contains($0) ? next.removeFirst() : $0 }
        return merged + next
    }
}
