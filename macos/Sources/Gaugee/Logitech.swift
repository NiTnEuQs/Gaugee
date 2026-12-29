import Foundation
import IOKit.hid

/// Protocole HID++ 2.0 des appareils Logitech.
final class Logitech {
    static let reportLength = 20
    private static let softwareId: UInt8 = 0x0B // distingue nos réponses de celles destinées à G HUB ou Options+

    private let device: IOHIDDevice
    private let buffer = UnsafeMutablePointer<UInt8>.allocate(capacity: 64)
    private var received: [[UInt8]] = []
    private let runLoop = CFRunLoopGetCurrent()!

    init?(_ device: IOHIDDevice) {
        self.device = device
        guard IOHIDDeviceOpen(device, IOOptionBits(kIOHIDOptionsTypeNone)) == kIOReturnSuccess else { buffer.deallocate(); return nil }
        IOHIDDeviceRegisterInputReportCallback(device, buffer, 64, { context, _, _, _, _, report, length in
            Unmanaged<Logitech>.fromOpaque(context!).takeUnretainedValue().received.append(Array(UnsafeBufferPointer(start: report, count: length)))
        }, Unmanaged.passUnretained(self).toOpaque())
        IOHIDDeviceScheduleWithRunLoop(device, runLoop, CFRunLoopMode.defaultMode.rawValue)
    }

    /// À appeler sur le fil qui a créé l'objet.
    func close() {
        IOHIDDeviceUnscheduleFromRunLoop(device, runLoop, CFRunLoopMode.defaultMode.rawValue)
        IOHIDDeviceRegisterInputReportCallback(device, buffer, 64, nil, nil)
        IOHIDDeviceClose(device, IOOptionBits(kIOHIDOptionsTypeNone))
        buffer.deallocate()
    }

    func read(slot: UInt8) -> (name: String, kind: Kind, battery: Battery?)? {
        func feature(_ id: UInt16) -> UInt8? {
            request(slot, 0, 0, [UInt8(id >> 8), UInt8(id & 0xFF)]).flatMap { $0[0] > 0 ? $0[0] : nil }
        }
        guard let naming = feature(0x0005), let length = request(slot, naming, 0)?[0] else { return nil }
        var name = ""
        while name.count < Int(length), let part = request(slot, naming, 1, [UInt8(name.count)]) {
            let text = String(decoding: part.prefix { $0 != 0 }, as: UTF8.self)
            if text.isEmpty { break }
            name += text
        }
        if name.isEmpty { return nil }
        let kind: Kind
        switch request(slot, naming, 2)?[0] {
        case 0: kind = .keyboard
        case 3, 4, 5: kind = .mouse
        case 8: kind = .headset
        case 11, 12: kind = .gamepad
        default: kind = .other
        }
        var battery: Battery?
        if let unified = feature(0x1004) { battery = Self.parseLevel(request(slot, unified, 1)) }
        else if let status = feature(0x1000) { battery = Self.parseLevel(request(slot, status, 0)) }
        else if let voltage = feature(0x1001) { battery = Self.parseVoltage(request(slot, voltage, 0)) }
        return (String(name.prefix(Int(length))), kind, battery)
    }

    private func request(_ slot: UInt8, _ feature: UInt8, _ function: UInt8, _ arguments: [UInt8] = []) -> [UInt8]? {
        let call = function << 4 | Self.softwareId
        var report = [0x11, slot, feature, call] + arguments
        report += [UInt8](repeating: 0, count: Self.reportLength - report.count)
        received.removeAll()
        guard IOHIDDeviceSetReport(device, kIOHIDReportTypeOutput, 0x11, report, report.count) == kIOReturnSuccess else { return nil }
        let deadline = Date().addingTimeInterval(0.4)
        while Date() < deadline {
            CFRunLoopRunInMode(.defaultMode, 0.05, true)
            for r in received where r.count >= 6 && r[1] == slot {
                if r[0] == 0x11, r.count >= Self.reportLength, r[2] == feature, r[3] == call { return Array(r[4..<Self.reportLength]) }
                // Refus de l'appareil (0xFF) ou du récepteur (0x8F, emplacement vide ou appareil en veille).
                if r[2] == 0xFF || r[2] == 0x8F, r[3] == feature, r[4] == call { return nil }
            }
            received.removeAll()
        }
        return nil
    }

    // 0x1004 et 0x1000 partagent le même format utile : [pourcentage, _, état].
    static func parseLevel(_ p: [UInt8]?) -> Battery? {
        guard let p, p.count >= 3, p[0] <= 100 else { return nil }
        return Battery(percent: Int(p[0]), charging: (1...3).contains(p[2]))
    }

    private static let curve = [(3500, 0), (3579, 2), (3646, 5), (3671, 10), (3717, 20), (3751, 30), (3778, 40),
                                (3811, 50), (3859, 60), (3922, 70), (3989, 80), (4067, 90), (4186, 100)]

    static func parseVoltage(_ p: [UInt8]?) -> Battery? {
        guard let p, p.count >= 3 else { return nil }
        let mv = Int(p[0]) << 8 | Int(p[1])
        let percent: Int
        switch curve.firstIndex(where: { $0.0 >= mv }) {
        case nil: percent = 100
        case 0: percent = 0
        case let i?:
            let (a, b) = (curve[i - 1], curve[i])
            percent = a.1 + (mv - a.0) * (b.1 - a.1) / (b.0 - a.0)
        }
        return Battery(percent: percent, charging: p[2] & 0x80 != 0)
    }
}
