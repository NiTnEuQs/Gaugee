import AppKit
import GameController
import IOKit.hid

struct Pad { var name: String; var battery: Battery? }

/// Lit les appareils branchés ou connectés et leur batterie. `scan` s'exécute hors du fil principal.
final class Scanner {
    private var lastWireless: [String: Device] = [:] // un appareil Logitech en veille ne répond plus
    private let manager = IOHIDManagerCreate(kCFAllocatorDefault, IOOptionBits(kIOHIDOptionsTypeNone))

    init() { IOHIDManagerSetDeviceMatching(manager, nil) }

    /// Appelle `changed` à chaque branchement ou débranchement.
    static func watch(_ changed: @escaping () -> Void) -> AnyObject {
        final class Box { let call: () -> Void; init(_ c: @escaping () -> Void) { call = c } }
        let manager = IOHIDManagerCreate(kCFAllocatorDefault, IOOptionBits(kIOHIDOptionsTypeNone))
        let callback: IOHIDDeviceCallback = { context, _, _, _ in Unmanaged<Box>.fromOpaque(context!).takeUnretainedValue().call() }
        let context = Unmanaged.passRetained(Box(changed)).toOpaque() // gardé pendant toute la vie de l'app
        IOHIDManagerSetDeviceMatching(manager, nil)
        IOHIDManagerRegisterDeviceMatchingCallback(manager, callback, context)
        IOHIDManagerRegisterDeviceRemovalCallback(manager, callback, context)
        IOHIDManagerScheduleWithRunLoop(manager, CFRunLoopGetMain(), CFRunLoopMode.defaultMode.rawValue)
        return manager
    }

    // ---- À lire sur le fil principal ----

    static func pads() -> [Pad] {
        GCController.controllers().map { c in
            let battery = c.battery.flatMap { b -> Battery? in
                b.batteryState == .unknown ? nil : Battery(percent: Int((b.batteryLevel * 100).rounded()), charging: b.batteryState == .charging)
            }
            return Pad(name: c.vendorName ?? c.productCategory, battery: battery)
        }
    }

    static func monitors() -> [Device] {
        NSScreen.screens.map { s in
            Device(id: s.identifier, name: s.localizedName, kind: .monitor, connection: CGDisplayIsBuiltin(s.displayID) != 0 ? "Écran intégré" : "Écran")
        }
    }

    // ---- Lecture complète ----

    func scan(pads: [Pad], monitors: [Device]) -> [Device] {
        let bluetooth = Self.run("/usr/sbin/system_profiler", ["SPBluetoothDataType", "-json"], timeout: 15).map(Self.parseBluetooth) ?? []
        var devices = bluetooth + usbDevices()
        for apple in Self.appleBatteries() {
            if let i = devices.firstIndex(where: { $0.battery == nil && $0.name == apple.name }) { devices[i].battery = apple.battery }
        }
        Self.merge(pads, into: &devices)
        Self.merge(Audio.devices(), into: &devices)
        return (devices + monitors).sorted {
            ($0.battery == nil ? 1 : 0, $0.name, $0.id) < ($1.battery == nil ? 1 : 0, $1.name, $1.id)
        }
    }

    static func merge(_ pads: [Pad], into devices: inout [Device]) {
        for (i, pad) in pads.enumerated() {
            let candidates = devices.indices.filter { devices[$0].kind == .gamepad && devices[$0].battery == nil }
            let match = candidates.first { devices[$0].name.localizedCaseInsensitiveContains(pad.name) || pad.name.localizedCaseInsensitiveContains(devices[$0].name) }
                ?? (candidates.count == 1 && pads.count == 1 ? candidates[0] : nil)
            if let match { devices[match].battery = pad.battery; continue }
            // Batterie déjà lue par Bluetooth : la manette a déjà sa ligne.
            if devices.contains(where: { $0.kind == .gamepad && $0.name == pad.name }) { continue }
            devices.append(Device(id: "pad:\(pad.name):\(i)", name: pad.name, kind: .gamepad, connection: "Manette", battery: pad.battery))
        }
    }

    static func merge(_ audio: [Audio.Info], into devices: inout [Device]) {
        for a in audio {
            let same = devices.firstIndex { ($0.kind == .headset || $0.kind == .speaker) && $0.connection == "Bluetooth" && $0.name == a.name }
            if a.isOutput {
                if let same { devices[same].output = a.uid; continue }
                devices.append(Device(id: a.uid, name: a.name, kind: .speaker, connection: "Sortie audio · " + a.transport, output: a.uid))
            } else if same == nil, a.transport == "USB", !devices.contains(where: { $0.name == a.name }) {
                devices.append(Device(id: a.uid, name: a.name, kind: .microphone, connection: a.transport))
            }
        }
    }

    // ---- Bluetooth ----

    static func parseBluetooth(_ json: Data) -> [Device] {
        guard let root = try? JSONSerialization.jsonObject(with: json) as? [String: Any],
              let sections = root["SPBluetoothDataType"] as? [[String: Any]] else { return [] }
        return sections.flatMap { $0["device_connected"] as? [[String: Any]] ?? [] }.flatMap { $0 }.compactMap { name, value in
            guard let info = value as? [String: Any] else { return nil }
            func level(_ key: String) -> Int? {
                (info["device_batteryLevel" + key] as? String).flatMap { Int($0.filter(\.isNumber)) }.flatMap { (0...100).contains($0) ? $0 : nil }
            }
            // Écouteurs : l'oreillette la plus faible décide ; le détail est donné à côté.
            let left = level("Left"), right = level("Right"), box = level("Case")
            let percent = level("Main") ?? [left, right].compactMap { $0 }.min()
            let note = [left.map { "gauche \($0) %" }, right.map { "droite \($0) %" }, box.map { "boîtier \($0) %" }].compactMap { $0 }.joined(separator: ", ")
            return Device(id: info["device_address"] as? String ?? name, name: name, kind: kind(info["device_minorType"] as? String ?? "", name),
                          connection: "Bluetooth", battery: percent.map { Battery(percent: $0) }, note: note.isEmpty ? nil : note)
        }
    }

    static func kind(_ minor: String, _ name: String) -> Kind {
        let text = (minor + " " + name).lowercased()
        func has(_ words: String...) -> Bool { words.contains { text.contains($0) } }
        if has("keyboard", "clavier") { return .keyboard }
        if has("mouse", "trackpad", "souris") { return .mouse }
        if has("gamepad", "joystick", "controller", "dualsense", "dualshock", "xbox") { return .gamepad }
        if has("headphone", "headset", "airpods", "casque", "buds") { return .headset }
        if has("speaker", "enceinte") { return .speaker }
        if has("phone") { return .phone }
        if has("microphone") { return .microphone }
        return .other
    }

    /// Claviers, souris et trackpads Apple, y compris branchés en USB.
    static func appleBatteries() -> [Pad] {
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("AppleDeviceManagementHIDEventService"), &iterator) == KERN_SUCCESS else { return [] }
        defer { IOObjectRelease(iterator) }
        var found: [Pad] = []
        while case let service = IOIteratorNext(iterator), service != 0 {
            defer { IOObjectRelease(service) }
            func value(_ key: String) -> Any? { IORegistryEntryCreateCFProperty(service, key as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue() }
            if let name = value("Product") as? String, let percent = value("BatteryPercent") as? Int, (0...100).contains(percent) {
                found.append(Pad(name: name, battery: Battery(percent: percent)))
            }
        }
        return found
    }

    // ---- USB ----

    private struct Interface { let device: IOHIDDevice; let entry: UInt64; let usages: [(page: Int, usage: Int)] }

    private func usbDevices() -> [Device] {
        guard let all = IOHIDManagerCopyDevices(manager) as? Set<IOHIDDevice> else { return [] }
        var groups: [Int: [Interface]] = [:]
        for d in all {
            func value(_ key: String) -> Any? { IOHIDDeviceGetProperty(d, key as CFString) }
            guard value(kIOHIDTransportKey) as? String == "USB", value("Built-In") as? Bool != true, let location = value(kIOHIDLocationIDKey) as? Int else { continue }
            var entry: UInt64 = 0
            IORegistryEntryGetRegistryEntryID(IOHIDDeviceGetService(d), &entry)
            let usages = (value(kIOHIDDeviceUsagePairsKey) as? [[String: Int]] ?? []).map { ($0[kIOHIDDeviceUsagePageKey] ?? 0, $0[kIOHIDDeviceUsageKey] ?? 0) }
            groups[location, default: []].append(Interface(device: d, entry: entry, usages: usages))
        }
        return groups.flatMap { read(location: $0.key, $0.value.sorted { $0.entry < $1.entry }) }
    }

    private func read(location: Int, _ interfaces: [Interface]) -> [Device] {
        let first = interfaces[0].device
        let id = "usb:\(location):\(IOHIDDeviceGetProperty(first, kIOHIDVendorIDKey as CFString) as? Int ?? 0):\(IOHIDDeviceGetProperty(first, kIOHIDProductIDKey as CFString) as? Int ?? 0)"
        let name = (IOHIDDeviceGetProperty(first, kIOHIDProductKey as CFString) as? String)?.trimmingCharacters(in: .whitespaces) ?? "Appareil inconnu"
        let vendor = IOHIDDeviceGetProperty(first, kIOHIDVendorIDKey as CFString) as? Int, product = IOHIDDeviceGetProperty(first, kIOHIDProductIDKey as CFString) as? Int

        // Seulement les interfaces sans clavier ni souris : ouvrir les autres demanderait l'autorisation « Surveillance de l'entrée ».
        if vendor == 0x046D, let port = interfaces.first(where: { i in
            i.usages.contains { $0.page >= 0xFF00 } && !i.usages.contains { $0.page == 1 && [2, 6, 7].contains($0.usage) }
                && IOHIDDeviceGetProperty(i.device, kIOHIDMaxOutputReportSizeKey as CFString) as? Int ?? 0 >= Logitech.reportLength
        }), let link = Logitech(port.device) {
            defer { link.close() }
            if let product, product & 0xFF00 == 0xC500 {
                let wireless = readReceiver(id, link)
                if !wireless.isEmpty { return wireless }
            } else if let wired = link.read(slot: 0xFF) {
                return [Device(id: id, name: wired.name, kind: wired.kind, connection: "USB", battery: wired.battery)]
            }
        }

        // Beaucoup de souris exposent aussi un clavier (et inversement) : la première interface donne le vrai type.
        let desktop = interfaces.flatMap(\.usages).filter { $0.page == 1 }.map(\.usage)
        let kind: Kind? = desktop.contains(4) || desktop.contains(5) ? .gamepad : desktop.first { $0 == 2 || $0 == 6 }.map { $0 == 2 ? .mouse : .keyboard }
        return kind.map { [Device(id: id, name: name, kind: $0, connection: "USB")] } ?? []
    }

    private func readReceiver(_ id: String, _ link: Logitech) -> [Device] {
        (1...6).compactMap { slot in
            let key = "\(id):\(slot)", last = lastWireless[key]
            guard let r = link.read(slot: UInt8(slot)) else {
                return last.map { var d = $0; d.asleep = true; return d }
            }
            let device = Device(id: key, name: r.name, kind: r.kind, connection: "Sans fil (récepteur USB)", battery: r.battery ?? last?.battery)
            lastWireless[key] = device
            return device
        }
    }

    /// Sortie complète d'une commande, ou nil si elle ne répond pas à temps.
    static func run(_ exe: String, _ arguments: [String], timeout: TimeInterval) -> Data? {
        try? Subscriptions.run(exe, arguments, marker: nil, timeout: timeout).data(using: .utf8)
    }
}

extension NSScreen {
    var displayID: CGDirectDisplayID { deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID ?? 0 }

    /// Identifiant qui reste le même quand l'écran est débranché puis rebranché.
    var identifier: String {
        CGDisplayCreateUUIDFromDisplayID(displayID).map { CFUUIDCreateString(nil, $0.takeRetainedValue()) as String } ?? "écran \(displayID)"
    }
}
