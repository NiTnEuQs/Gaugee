import AppKit
import SwiftUI

/// « Gaugee --selftest [dossier] » : vérifie les calculs et les gestes, puis renvoie 0 si tout est bon. Avec un dossier, y dessine aussi les vues.
@MainActor
enum SelfTest {
    static func run() -> Never {
        var number = 0, failed = 0
        func check(_ ok: Bool, _ what: String) {
            number += 1
            if !ok { failed += 1 }
            print("\(ok ? "ok" : "ÉCHEC") \(number) \(what)")
        }
        func json(_ s: String) -> [String: Any] { try! JSONSerialization.jsonObject(with: Data(s.utf8)) as! [String: Any] }
        func quotas(_ read: () throws -> [Quota]) -> String {
            do {
                var utc = Calendar(identifier: .gregorian)
                utc.timeZone = TimeZone(identifier: "UTC")!
                return try read().map { "\($0.minutes):\($0.percent):\($0.reset.map { String(utc.component(.hour, from: $0)) } ?? "")" }.joined(separator: " ")
            } catch let e as Subscriptions.Unavailable { return e.message } catch { return "erreur" }
        }
        func claude(_ inner: String) -> String { quotas { try Subscriptions.parseClaude(json(#"{"response":{"response":{\#(inner)}}}"#)) } }

        check(Logitech.parseLevel([36, 4, 0]) == Battery(percent: 36), "Logitech : niveau")
        check(Logitech.parseLevel([80, 8, 1]) == Battery(percent: 80, charging: true) && Logitech.parseLevel(nil) == nil, "Logitech : charge")
        check(Logitech.parseVoltage([0x0E, 0xE3, 0]) == Battery(percent: 50) && Logitech.parseVoltage([0x10, 0x68, 0x80]) == Battery(percent: 100, charging: true)
            && Logitech.parseVoltage([0x0C, 0, 0]) == Battery(percent: 0), "Logitech : tension")

        let bluetooth = Scanner.parseBluetooth(Data("""
        {"SPBluetoothDataType":[{"controller_properties":{},"device_connected":[
          {"AirPods":{"device_address":"A","device_batteryLevelCase":"40%","device_batteryLevelLeft":"80%","device_batteryLevelRight":"75%","device_minorType":"Headphones"}},
          {"MX Master 3":{"device_address":"B","device_batteryLevelMain":"55%","device_minorType":"Mouse"}},
          {"DualSense Wireless Controller":{"device_address":"C","device_minorType":"Gamepad"}}],
         "device_not_connected":[{"Vieux casque":{"device_address":"D","device_batteryLevelMain":"10%"}}]}]}
        """.utf8))
        check(bluetooth.count == 3 && bluetooth[0].battery?.percent == 75 && bluetooth[0].note == "gauche 80 %, droite 75 %, boîtier 40 %" && bluetooth[0].kind == .headset, "Bluetooth : écouteurs")
        check(bluetooth[1].battery?.percent == 55 && bluetooth[1].kind == .mouse && bluetooth[2].battery == nil, "Bluetooth : souris")
        var merged = bluetooth
        Scanner.merge([Pad(name: "DualSense Wireless Controller", battery: Battery(percent: 90))], into: &merged)
        Scanner.merge([Audio.Info(uid: "u1", name: "AirPods", transport: "Bluetooth", isOutput: true), Audio.Info(uid: "u2", name: "Enceintes", transport: "USB", isOutput: true)], into: &merged)
        check(merged.count == 4 && merged[2].battery?.percent == 90 && merged[0].output == "u1" && !merged[0].isSound && merged[3].isSound, "Fusion des manettes et du son")

        check(claude(#""rate_limits_available":true,"rate_limits":{"five_hour":{"utilization":23.6,"resets_at":"2026-01-02T18:00:00.123456+00:00"},"seven_day":{"utilization":null,"resets_at":null}}"#) == "300:24:18", "Claude")
        check(claude(#""rate_limits_available":false,"rate_limits":null"#) == "Non connecté"
            && claude(#""rate_limits_available":false,"subscription_type":"pro""#) == "Cet abonnement ne communique pas ses limites", "Claude : non connecté")
        check(quotas { try Subscriptions.parseCodex(json(#"{"id":1,"result":{"rateLimits":{"primary":{"usedPercent":7,"windowDurationMins":300,"resetsAt":1767376800},"secondary":{"usedPercent":150,"windowDurationMins":10080,"resetsAt":null}}}}"#)) } == "300:7:18 10080:100:", "ChatGPT")
        check(quotas { try Subscriptions.parseGrok(json(#"{"status":"ok","usedPercent":41.2,"period":"weekly","resetsAt":"2026-01-02T18:00:00Z"}"#)) } == "10080:41:18", "Grok")
        check(quotas { try Subscriptions.parseMuse(json(#"{"allowance":{"window":{"usedPercent":12,"resetsAtMs":1767376800000,"windowDurationMins":300},"weekly":null}}"#)) } == "300:12:18", "Muse Code")
        let week = Subscriptions.toRow("x", "Muse Code", Quota(minutes: 10080, percent: 90), now: Date())
        check(week.id == "x:10080" && week.label == "Muse 7j" && week.connection == "Semaine", "Ligne d'abonnement")

        let agents = (try? Agents.parse(#"""
        [{"pid":1,"cwd":"C:\\Dev\\Site","kind":"interactive","startedAt":1,"sessionId":"a","name":"site-25","status":"busy"},{"pid":2,"cwd":"/x/api/","kind":"interactive","startedAt":2,"sessionId":"b","status":"waiting","waitingFor":"permission prompt"},{"pid":3,"cwd":"/x","kind":"interactive","startedAt":3,"sessionId":"c","status":"idle"},{"id":"d","cwd":"/x","kind":"background","startedAt":4,"state":"working"},{"id":"e","cwd":"/x","kind":"background","startedAt":5,"state":"done","status":"idle"},{"id":"f","cwd":"/x","kind":"background","startedAt":6,"state":"blocked","name":"tests"}]
        """#)) ?? []
        check(agents.map(\.id) == ["b", "f", "a", "d"], "Agents : en attente d'abord, sans les inactifs")
        check(agents.first?.name == "api" && agents.first?.details == "Claude Code · attend votre autorisation" && agents[2].details == "Claude Code · au travail · Site", "Agents : texte")
        check(Agents.summary(agents) == "2 agents au travail, 2 agents vous attendent." && Agents.summary([]) == "Aucun agent au travail.", "Agents : résumé")
        check(Agents.shorten(agents).count == 4 && Agents.shorten(agents + agents).last?.name == "+5" && (try? Agents.parse("non")) == nil, "Agents : liste courte")

        let start = AgentDot.wave(at: Date(timeIntervalSinceReferenceDate: 3)), middle = AgentDot.wave(at: Date(timeIntervalSinceReferenceDate: 3.75))
        check(start == (1, 0.7) && abs(middle.scale - 1.6) < 0.001 && abs(middle.opacity - 0.35) < 0.001, "Agents : onde du point")

        func release(_ tag: String, _ name: String, _ digest: String) -> Update? {
            (try? Updates.parse(Data(#"{"tag_name":"\#(tag)","html_url":"https://page","assets":[{"name":"captures.zip","digest":"sha256:00","browser_download_url":"https://zip"},{"name":"\#(name)","digest":\#(digest),"browser_download_url":"https://dmg"}]}"#.utf8), current: "1.9")) ?? nil
        }
        let update = Update(version: "1.10", url: URL(string: "https://dmg"), sha256: "ab", page: URL(string: "https://page")!)
        check(release("v1.10", "Gaugee-1.10.dmg", #""sha256:ab""#) == update && release("v1.9", "Gaugee-1.9.dmg", #""sha256:ab""#) == nil, "Mise à jour : version plus récente")
        check(release("v2.0", "Gaugee-2.0.dmg", "null").map { $0.version == "2.0" && $0.url == nil } == true
            && release("v2.0", "autre.dmg", #""sha256:ab""#).map { $0.url == nil } == true, "Mise à jour : sans fichier vérifiable")
        check(Updates.isNewer("1.5.1", than: "1.5") && !Updates.isNewer("1.5.0", than: "1.5") && !Updates.isNewer("1.4", than: "1.5") && !Updates.isNewer("test", than: "1.5"), "Mise à jour : comparaison")
        check(Updates.status(nil, auto: true, tried: "1.10") == "Gaugee est à jour." && Updates.status(update, auto: false, tried: nil) == "La version 1.10 est disponible."
            && Updates.status(update, auto: true, tried: "1.9").hasSuffix("à la fermeture de cette fenêtre.") && Updates.status(update, auto: true, tried: "1.10").contains("n'a pas pu"), "Mise à jour : texte")
        check(!Settings().autoUpdate, "Mise à jour : automatique seulement sur demande")

        // Vrais processus : une ligne repérée, une sortie complète, un outil bloqué.
        check((try? Subscriptions.run("/bin/cat", [], marker: "deux", ["un", "deux", "trois"])) == "deux", "Outil : réponse repérée")
        check((try? Subscriptions.run("/bin/echo", ["bonjour"], marker: nil)) == "bonjour\n", "Outil : sortie complète")
        let before = Date()
        check((try? Subscriptions.run("/bin/sleep", ["30"], marker: nil, timeout: 1)) == nil && Date().timeIntervalSince(before) < 5, "Outil bloqué")
        for s in Subscriptions.services {
            let script = Subscriptions.loginScript(s, installed: false, done: "/tmp/fini")
            let file = FileManager.default.temporaryDirectory.appendingPathComponent("gaugee-test.sh")
            try? script.write(to: file, atomically: true, encoding: .utf8)
            let p = Process()
            (p.executableURL, p.arguments) = (URL(fileURLWithPath: "/bin/bash"), ["-n", file.path])
            try? p.run(); p.waitUntilExit()
            check(p.terminationStatus == 0 && script.contains("| " + s.shell), "Script de connexion \(s.name)")
        }

        check(VolumeDrag.target(50, 20, 900, 900) == 70 && VolumeDrag.target(50, -80, 900, 900) == 0 && VolumeDrag.target(40, 30, 900, 30) == 100 && VolumeDrag.target(40, 0, 0, 0) == 40, "Réglage du volume")
        check(OverlayPanel.snap(24, 1000) == 0 && OverlayPanel.snap(976, 1000) == 1 && OverlayPanel.snap(250, 1000) == 0.25 && OverlayPanel.snap(100, -5) == 0, "Aimant")
        check(Settings.merge(order: ["a", "absent", "b"], shown: ["b", "a", "c"]) == ["b", "absent", "a", "c"], "Ordre")
        let loaded = try? JSONDecoder().decode(Settings.self, from: Data(#"{"nameWidth":9999,"margin":-5,"opacity":0,"x":0.3,"y":9,"awakeLevels":{"a":99}}"#.utf8))
        check(loaded?.margin == 0 && loaded?.opacity == 0.2 && loaded?.y == 1 && loaded?.cell == nil && loaded?.awakeLevel("a") == 40 && loaded?.awakeLevel("b") == 10 && Settings().cell == 2 && loaded?.names == true && loaded?.nameWidth == 300 && Settings().nameWidth == 100, "Réglages")
        let tone = Speakers.Tone(rate: 48000, signal: Signal(level: 10, high: true))
        let sound = (0..<48000).map { _ in tone.next() }
        check(abs(sound[0]) < 0.001 && (sound.max() ?? 0) > 0.095 && (sound.max() ?? 1) <= 0.1, "Son anti-veille")

        // Vraies lectures : rien n'est attendu d'une machine de test, sinon qu'elles aboutissent.
        let real = Scanner().scan(pads: Scanner.pads(), monitors: Scanner.monitors())
        print("Appareils de ce Mac : \(real.map { "\($0.name) (\($0.connection))" })")
        for d in real where d.isSound { print("Volume de \(d.name) : \(String(describing: Audio.find(d.output!).flatMap(Audio.volume)))") }
        if let output = real.first(where: { $0.output != nil })?.output {
            let speakers = Speakers()
            check(speakers.apply([output: Signal(level: 2, high: false)]).isEmpty, "Anti-veille sur une vraie sortie")
            speakers.apply([:])
        }

        // Fenêtres, avec des appareils d'exemple ; les réglages de l'utilisateur ne sont ni lus ni modifiés.
        var settings = Settings()
        settings.volumes = ["speakers", "claude:300"]
        settings.awake = ["speakers"]
        settings.names = false // indicateur étroit, pour le déplacer librement même sur un petit écran
        let model = AppModel(settings: settings, persistent: false)
        model.display([
            Device(id: "m", name: "MX Master 3", kind: .mouse, connection: "Sans fil (récepteur USB)", battery: Battery(percent: 55)),
            Device(id: "g", name: "DualSense Wireless Controller", kind: .gamepad, connection: "Bluetooth", battery: Battery(percent: 18, charging: true)),
            Device(id: "a", name: "AirPods Pro", kind: .headset, connection: "Bluetooth", battery: Battery(percent: 100), note: "gauche 100 %, droite 100 %, boîtier 40 %"),
            Device(id: "speakers", name: "Haut-parleurs du MacBook", kind: .speaker, connection: "Sortie audio · Intégrée", output: "speakers"),
            Device(id: "d", name: "Studio Display", kind: .monitor, connection: "Écran")
        ], subscriptions: [
            Subscriptions.toRow("claude", "Claude", Quota(minutes: 300, percent: 23, reset: Date().addingTimeInterval(7200)), now: Date()),
            Subscriptions.toRow("claude", "Claude", Quota(minutes: 10080, percent: 85, reset: Date().addingTimeInterval(200_000)), now: Date()),
            Device(id: "codex", name: "ChatGPT", kind: .subscription, connection: "Non connecté", signIn: true)
        ], volumes: ["speakers": Volume(percent: 42)])

        Mouse.simulated = true
        var opened = 0
        let window = AppDelegate.makeWindow(model), overlay = OverlayPanel(model: model) { opened += 1 }
        window.makeKeyAndOrderFront(nil)
        func settle() { RunLoop.main.run(until: Date().addingTimeInterval(0.5)) }
        settle()

        func send(_ type: NSEvent.EventType, _ screen: NSPoint, clicks: Int = 1) {
            let at = overlay.convertPoint(fromScreen: screen)
            overlay.sendEvent(NSEvent.mouseEvent(with: type, location: at, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                 windowNumber: overlay.windowNumber, context: nil, eventNumber: 0, clickCount: clicks, pressure: 1)!)
        }
        let area = OverlayPanel.target(model.settings).visibleFrame
        check(overlay.isVisible && abs(overlay.frame.maxX - (area.maxX - 8)) <= 1 && abs(overlay.frame.maxY - (area.maxY - 8)) <= 1, "Indicateur en haut à droite \(overlay.frame) dans \(area)")
        let width = overlay.frame.width
        let edge = NSPoint(x: overlay.frame.minX + 5, y: overlay.frame.midY)
        send(.leftMouseDown, edge)
        send(.leftMouseDragged, NSPoint(x: area.midX, y: area.midY))
        send(.leftMouseUp, NSPoint(x: area.midX, y: area.midY))
        settle()
        check(abs(overlay.frame.minX - (area.midX - 5)) <= 2 && abs(overlay.frame.midY - area.midY) <= 2, "Indicateur déplacé \(overlay.frame)")
        send(.leftMouseDown, NSPoint(x: overlay.frame.minX + 5, y: overlay.frame.midY), clicks: 2)
        check(opened == 1, "Double-clic")
        check(overlay.frame.width == width, "Largeur constante")
        model.display(agents: [
            Agent(id: "b", name: "api-25", details: "Claude Code · attend votre autorisation · api", waiting: true),
            Agent(id: "a", name: "Refonte du site", details: "Claude Code · au travail · Site", waiting: false)
        ], status: "1 agent au travail, 1 agent vous attend.")
        settle()
        let withAgents = overlay.frame.width
        check(withAgents > width + 100, "Agents dans l'indicateur")
        func picture() -> Data? {
            let view = overlay.contentView!
            guard let image = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return nil }
            view.cacheDisplay(in: view.bounds, to: image)
            return image.tiffRepresentation
        }
        let calm = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion, first = picture()
        settle()
        check(first != nil && (picture() != first) == !calm && overlay.frame.width == withAgents, "Agents : point animé (animations réduites : \(calm))")
        model.display(update: update)
        settle()
        let updated = overlay.frame.width
        check(updated > withAgents + 20, "Mise à jour signalée dans l'indicateur")
        func named(_ limit: Double) -> CGFloat {
            (model.settings.names, model.settings.nameWidth) = (true, limit)
            settle()
            return overlay.frame.width
        }
        // Quatre noms (souris, manette, casque, enceintes) coupés à 40 points, avec leur écart de 7.
        let all = named(300), cut = named(40), normal = named(100)
        check(abs(cut - updated - 188) <= 4 && cut < normal && normal < all, "Noms coupés : \(updated), \(cut), \(normal), \(all)")

        if let folder = CommandLine.arguments.last, folder != "--selftest" {
            func draw(_ view: NSView, _ name: String) {
                guard let image = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
                view.cacheDisplay(in: view.bounds, to: image)
                try? image.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: folder).appendingPathComponent(name))
            }
            window.setContentSize(NSSize(width: 540, height: 1320))
            let flyout = NSWindow(contentRect: .zero, styleMask: [.titled], backing: .buffered, defer: false)
            flyout.contentView = NSHostingView(rootView: FlyoutView(model: model, open: {}, quit: {}))
            flyout.setContentSize(flyout.contentView!.fittingSize)
            flyout.orderFront(nil)
            settle()
            draw(window.contentView!, "fenetre.png")
            draw(flyout.contentView!, "volet.png")
            draw(overlay.contentView!, "indicateur.png")
            model.settings.vertical = true
            settle()
            draw(overlay.contentView!, "indicateur-vertical.png")
        }
        print(failed == 0 ? "Tout est bon." : "\(failed) échec(s).")
        exit(failed == 0 ? 0 : 1)
    }
}
