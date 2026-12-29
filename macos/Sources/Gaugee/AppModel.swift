import AppKit
import GameController
import ServiceManagement
import SwiftUI

/// État partagé par la fenêtre, le volet et l'indicateur.
@MainActor
final class AppModel: ObservableObject {
    @Published private(set) var devices: [Device] = []
    @Published private(set) var subscriptions: [Device] = []
    @Published private(set) var agents: [Agent] = []
    @Published private(set) var agentStatus = ""
    @Published private(set) var update: Update?
    @Published private(set) var updating = false
    @Published private var updateMessage: String? // étape en cours ou échec
    @Published private(set) var volumes: [String: Volume] = [:]
    @Published private(set) var status = "Recherche des périphériques…"
    @Published private(set) var subscriptionStatus = "Lecture de l'utilisation…"
    @Published private(set) var signingIn: Set<String> = []
    @Published private(set) var screens: [NSScreen] = NSScreen.screens
    @Published var settings: Settings {
        didSet {
            guard settings != oldValue else { return }
            if persistent { settings.save() }
            if (settings.awake, settings.awakeLevels, settings.highTone) != (oldValue.awake, oldValue.awakeLevels, oldValue.highTone) { keepSpeakersAwake() }
            if settings.agents != oldValue.agents { readAgents() }
        }
    }

    private let persistent: Bool
    private let scanner = Scanner()
    private let speakers = Speakers()
    private var audioIDs: [String: UInt32] = [:]
    private var scanned = false, scanning = false, scanAgain = false, asking = false, askAgain = false, readingAgents = false
    var windowOpen = false { didSet { installIfAutomatic() } }
    private var watcher: AnyObject?, pending: Timer?, updateTimer: Timer?

    init(settings: Settings, persistent: Bool = true) { (self.settings, self.persistent) = (settings, persistent) }

    static let subscriptionHelp = "Part déjà utilisée. Cochez une période pour l'afficher dans l'indicateur."

    func start() {
        GCController.shouldMonitorBackgroundEvents = true
        watcher = Scanner.watch { [weak self] in MainActor.assumeIsolated { self?.refreshSoon() } }
        Audio.watch { [weak self] in MainActor.assumeIsolated { self?.refreshSoon() } }
        for name in [Notification.Name.GCControllerDidConnect, .GCControllerDidDisconnect, NSApplication.didChangeScreenParametersNotification] {
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.screens = NSScreen.screens; self?.refreshSoon() }
            }
        }
        every(30) { $0.refresh() }
        every(0.25) { $0.readVolumes() }
        every(300) { $0.readSubscriptions() }
        every(5) { $0.readAgents() }
        checkUpdates()
        refresh()
        readSubscriptions()
        readAgents()
    }

    private func every(_ seconds: TimeInterval, _ action: @escaping @MainActor (AppModel) -> Void) {
        let timer = Timer(timeInterval: seconds, repeats: true) { [weak self] _ in MainActor.assumeIsolated { if let self { action(self) } } }
        timer.tolerance = seconds / 10
        RunLoop.main.add(timer, forMode: .common)
    }

    // Un branchement déclenche une rafale d'annonces : on attend qu'elle se calme.
    private func refreshSoon() {
        pending?.invalidate()
        pending = Timer.scheduledTimer(withTimeInterval: 1, repeats: false) { [weak self] _ in MainActor.assumeIsolated { self?.refresh() } }
    }

    func refresh() {
        if scanning { scanAgain = true; return }
        scanning = true
        let (pads, monitors, scanner) = (Scanner.pads(), Scanner.monitors(), scanner)
        DispatchQueue.global(qos: .utility).async {
            let found = scanner.scan(pads: pads, monitors: monitors)
            DispatchQueue.main.async { MainActor.assumeIsolated { self.show(found) } }
        }
    }

    private func show(_ found: [Device]) {
        scanning = false
        scanned = true
        display(found)
        keepSpeakersAwake()
        if scanAgain { scanAgain = false; refresh() }
    }

    func display(_ found: [Device], subscriptions: [Device]? = nil, volumes: [String: Volume]? = nil) {
        let sorted = sort(found)
        if sorted != devices { devices = sorted }
        if let subscriptions { self.subscriptions = subscriptions; subscriptionStatus = Self.subscriptionHelp }
        if let volumes { self.volumes = volumes } else { audioIDs = [:]; readVolumes() }
        ready()
    }

    private func ready() {
        let text = devices.isEmpty ? "Aucun périphérique connecté." : "Cochez les appareils à afficher dans l'indicateur. Glissez une ligne pour la déplacer."
        if status != text { status = text }
    }

    func readSubscriptions() {
        if asking { askAgain = true; return }
        asking = true
        DispatchQueue.global(qos: .utility).async {
            let found = Subscriptions.read()
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    self.asking = false
                    if found != self.subscriptions { self.subscriptions = found }
                    if self.signingIn.isEmpty { self.subscriptionStatus = Self.subscriptionHelp }
                    if self.askAgain { self.askAgain = false; self.readSubscriptions() }
                }
            }
        }
    }

    private func readAgents() {
        guard persistent else { return }
        guard settings.agents else { display(agents: [], status: ""); return }
        if readingAgents { return }
        readingAgents = true
        DispatchQueue.global(qos: .utility).async {
            let (found, status) = Agents.read()
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    self.readingAgents = false
                    if self.settings.agents { self.display(agents: found, status: status) } // décoché entre-temps
                }
            }
        }
    }

    func display(agents found: [Agent], status: String) {
        if found != agents { agents = found }
        if status != agentStatus { agentStatus = status }
    }

    // ---- Mises à jour ----

    var updateStatus: String { updateMessage ?? Updates.status(update, auto: settings.autoUpdate, tried: settings.updateTried) }
    var updateAction: String? { update.map { ($0.url == nil ? "Voir la " : "Installer la ") + $0.version } }

    func display(update found: Update?) { update = found }

    func checkUpdates() {
        guard !updating else { return }
        updating = true
        updateMessage = "Recherche de mises à jour…"
        Task {
            var failure: String?
            do { update = try await Updates.check() } catch { failure = "Vérification impossible : GitHub ne répond pas." }
            updating = false
            updateMessage = failure
            // À l'ouverture de session, le réseau n'est pas toujours prêt.
            updateTimer?.invalidate()
            updateTimer = Timer.scheduledTimer(withTimeInterval: failure == nil ? 6 * 3600 : 600, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.checkUpdates() }
            }
            installIfAutomatic()
        }
    }

    // Jamais pendant que la fenêtre est ouverte, et une seule fois par version : un échec se reproduirait en boucle.
    private func installIfAutomatic() {
        if settings.autoUpdate, !windowOpen, let update, update.url != nil, update.version != settings.updateTried { installUpdate(automatic: true) }
    }

    func installUpdate(automatic: Bool = false) {
        guard !updating, let next = update else { return }
        guard next.url != nil else { NSWorkspace.shared.open(next.page); return }
        updating = true
        updateMessage = "Téléchargement de la version \(next.version)…"
        Task {
            var failure: String?
            do {
                let image = try await Updates.download(next)
                if !automatic || (settings.autoUpdate && !windowOpen) { // fenêtre ouverte entre-temps : ce sera à sa fermeture
                    settings.updateTried = next.version
                    try await Updates.replace(with: image)
                    try Updates.relaunch(tray: automatic)
                    return
                }
            } catch { failure = "Mise à jour impossible : \(error.localizedDescription)" }
            updating = false
            updateMessage = failure
        }
    }

    func signIn(_ device: Device) {
        guard !signingIn.contains(device.id) else { return }
        if !Subscriptions.isInstalled(device.id) {
            let site = URL(string: Subscriptions.service(device.id).installer)?.host ?? ""
            let alert = NSAlert()
            alert.messageText = "Installer l'outil officiel de \(device.name) ?"
            alert.informativeText = "Pour lire l'utilisation de \(device.name), Gaugee doit d'abord installer l'outil officiel fourni par \(site). Votre navigateur s'ouvrira ensuite pour la connexion."
            alert.addButton(withTitle: "Installer")
            alert.addButton(withTitle: "Annuler")
            guard alert.runModal() == .alertFirstButtonReturn else { return }
        }
        signingIn.insert(device.id)
        subscriptionStatus = "Connexion à \(device.name) : suivez les indications du Terminal et la page ouverte dans votre navigateur."
        Task {
            var result = Self.subscriptionHelp
            do {
                if try await !Subscriptions.signIn(device.id) { result = "L'outil de \(device.name) n'a pas pu être installé. Vérifiez votre connexion Internet, puis réessayez." }
            } catch { result = "Connexion à \(device.name) impossible : le Terminal ne s'est pas ouvert." }
            signingIn.remove(device.id)
            subscriptionStatus = result
            readSubscriptions()
        }
    }

    // ---- Volume ----

    private func readVolumes() {
        var next: [String: Volume] = [:]
        for d in devices where d.isSound {
            guard let uid = d.output, let id = audioIDs[uid] ?? Audio.find(uid) else { continue }
            audioIDs[uid] = id
            next[uid] = Audio.volume(id)
        }
        if next != volumes { volumes = next }
    }

    func setVolume(_ device: Device, _ percent: Int) {
        guard let uid = device.output, let id = audioIDs[uid] else { return }
        Audio.setVolume(id, percent)
        volumes[uid] = Volume(percent: percent)
    }

    // Les sorties débranchées sont ignorées ; la prochaine lecture les reprend à leur retour.
    private func keepSpeakersAwake() {
        guard persistent else { return }
        let wanted = devices.compactMap(\.output).filter(settings.awake.contains)
            .map { ($0, Signal(level: settings.awakeLevel($0), high: settings.highTone.contains($0))) }
        let failed = speakers.apply(Dictionary(wanted) { a, _ in a })
        if !failed.isEmpty { status = "Anti-veille impossible pour l'instant sur une sortie audio. Nouvel essai dans 30 secondes." } else if scanned { ready() }
    }

    // ---- Affichage ----

    func percent(_ d: Device) -> Int? { d.battery?.percent ?? volume(d)?.percent }
    func volume(_ d: Device) -> Volume? { d.isSound ? d.output.flatMap { volumes[$0] } : nil }

    func color(_ d: Device) -> Color {
        if d.isSound { return volume(d)?.muted == true ? .gray : Color(red: 0.30, green: 0.64, blue: 0.94) }
        let p = percent(d) ?? 0
        return Self.color(for: d.isQuota ? 100 - p : p) // un abonnement montre ce qui est utilisé
    }

    nonisolated static func color(for percent: Int) -> Color {
        percent > 50 ? Color(red: 0.18, green: 0.72, blue: 0.45) : percent > 20 ? Color(red: 0.94, green: 0.63, blue: 0.19) : Color(red: 0.91, green: 0.29, blue: 0.29)
    }

    func details(_ d: Device) -> String {
        [d.connection, d.asleep ? "en veille" : d.battery?.charging == true ? "en charge" : nil, d.note, volume(d)?.muted == true ? "muet" : nil]
            .compactMap { $0 }.joined(separator: " · ")
    }

    func icon(_ d: Device) -> String {
        switch d.kind {
        case .mouse: return "computermouse.fill"
        case .keyboard: return "keyboard.fill"
        case .gamepad: return "gamecontroller.fill"
        case .headset: return "headphones"
        case .microphone: return "mic.fill"
        case .phone: return "iphone"
        case .speaker: return volume(d)?.muted == true ? "speaker.slash.fill" : "speaker.wave.2.fill"
        case .monitor: return "display"
        case .subscription: return "sparkles"
        case .other: return "cable.connector"
        }
    }

    /// Les batteries sont affichées par défaut, les volumes et les abonnements seulement sur demande.
    func isShown(_ d: Device) -> Bool {
        d.isSound || d.isQuota ? settings.volumes.contains(d.output ?? d.id) : d.battery != nil && !settings.hidden.contains(d.id)
    }

    func setShown(_ d: Device, _ shown: Bool) {
        if d.isSound || d.isQuota {
            if shown { settings.volumes.insert(d.output ?? d.id) } else { settings.volumes.remove(d.output ?? d.id) }
        } else if shown { settings.hidden.remove(d.id) } else { settings.hidden.insert(d.id) }
    }

    var gauges: [Device] { devices + subscriptions.filter { $0.battery != nil } }
    var overlayRows: [Device] { settings.overlayEnabled ? gauges.filter { isShown($0) && percent($0) != nil } : [] }

    var overlayAgents: [Agent] { settings.overlayEnabled ? Agents.shorten(agents) : [] }

    // ---- Ordre ----

    private func sort(_ list: [Device]) -> [Device] {
        list.enumerated().sorted { a, b in
            (settings.order.firstIndex(of: a.element.id) ?? .max, a.offset) < (settings.order.firstIndex(of: b.element.id) ?? .max, b.offset)
        }.map(\.element)
    }

    func move(_ from: IndexSet, _ to: Int) {
        devices.move(fromOffsets: from, toOffset: to)
        settings.order = Settings.merge(order: settings.order, shown: devices.map(\.id))
    }

    // ---- Lancement à l'ouverture de session ----

    var launchAtLogin: Bool {
        get { SMAppService.mainApp.status == .enabled }
        set {
            objectWillChange.send()
            do { if newValue { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() } }
            catch { status = "Ouverture automatique non modifiée : \(error.localizedDescription)" }
        }
    }
}
