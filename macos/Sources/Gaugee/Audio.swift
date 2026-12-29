import AudioToolbox
import CoreAudio
import Foundation

/// Sorties et entrées audio de macOS, et leur volume.
enum Audio {
    struct Info: Equatable { let uid, name, transport: String; let isOutput: Bool }

    private static func address(_ selector: AudioObjectPropertySelector, _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
    }

    private static func get<T>(_ id: AudioObjectID, _ a: AudioObjectPropertyAddress, _ initial: T) -> T? {
        var a = a, value = initial, size = UInt32(MemoryLayout<T>.size)
        guard AudioObjectHasProperty(id, &a) else { return nil }
        return withUnsafeMutablePointer(to: &value) { AudioObjectGetPropertyData(id, &a, 0, nil, &size, $0) } == noErr ? value : nil
    }

    private static func text(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector) -> String? {
        get(id, address(selector), nil as Unmanaged<CFString>?).flatMap { $0 }?.takeRetainedValue() as String?
    }

    private static func ids() -> [AudioObjectID] {
        var a = address(kAudioHardwarePropertyDevices), size: UInt32 = 0
        let system = AudioObjectID(kAudioObjectSystemObject)
        guard AudioObjectGetPropertyDataSize(system, &a, 0, nil, &size) == noErr, size > 0 else { return [] }
        var list = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard AudioObjectGetPropertyData(system, &a, 0, nil, &size, &list) == noErr else { return [] }
        return Array(list.prefix(Int(size) / MemoryLayout<AudioObjectID>.size))
    }

    private static func hasStreams(_ id: AudioObjectID, _ scope: AudioObjectPropertyScope) -> Bool {
        var a = address(kAudioDevicePropertyStreams, scope), size: UInt32 = 0
        return AudioObjectGetPropertyDataSize(id, &a, 0, nil, &size) == noErr && size > 0
    }

    static func devices() -> [Info] {
        ids().compactMap { id in
            guard get(id, address(kAudioDevicePropertyIsHidden), UInt32(0)) ?? 0 == 0,
                  let uid = text(id, kAudioDevicePropertyDeviceUID), let name = text(id, kAudioObjectPropertyName) else { return nil }
            let transport: String
            switch get(id, address(kAudioDevicePropertyTransportType), UInt32(0)) ?? 0 {
            case kAudioDeviceTransportTypeBuiltIn: transport = "Intégrée"
            case kAudioDeviceTransportTypeUSB: transport = "USB"
            case kAudioDeviceTransportTypeBluetooth, kAudioDeviceTransportTypeBluetoothLE: transport = "Bluetooth"
            case kAudioDeviceTransportTypeHDMI: transport = "HDMI"
            case kAudioDeviceTransportTypeDisplayPort: transport = "DisplayPort"
            case kAudioDeviceTransportTypeAirPlay: transport = "AirPlay"
            case kAudioDeviceTransportTypeThunderbolt: transport = "Thunderbolt"
            default: transport = "Virtuelle"
            }
            return Info(uid: uid, name: name, transport: transport, isOutput: hasStreams(id, kAudioObjectPropertyScopeOutput))
        }
    }

    static func find(_ uid: String) -> AudioObjectID? { ids().first { text($0, kAudioDevicePropertyDeviceUID) == uid } }
    static func rate(_ id: AudioObjectID) -> Double { get(id, address(kAudioDevicePropertyNominalSampleRate), Float64(0)) ?? 0 }

    private static let level = address(kAudioHardwareServiceDeviceProperty_VirtualMainVolume, kAudioObjectPropertyScopeOutput)
    private static let mute = address(kAudioDevicePropertyMute, kAudioObjectPropertyScopeOutput)

    /// nil si la sortie n'a pas de volume réglable, comme beaucoup d'écrans HDMI.
    static func volume(_ id: AudioObjectID) -> Volume? {
        get(id, level, Float32(0)).map { Volume(percent: Int(($0 * 100).rounded()), muted: get(id, mute, UInt32(0)) ?? 0 != 0) }
    }

    static func setVolume(_ id: AudioObjectID, _ percent: Int) {
        var a = level, value = Float32(percent) / 100
        AudioObjectSetPropertyData(id, &a, 0, nil, UInt32(MemoryLayout<Float32>.size), &value)
        var m = mute, off: UInt32 = 0
        if AudioObjectHasProperty(id, &m) { AudioObjectSetPropertyData(id, &m, 0, nil, UInt32(MemoryLayout<UInt32>.size), &off) }
    }

    /// Appelle `changed` quand une sortie ou une entrée apparaît ou disparaît.
    static func watch(_ changed: @escaping () -> Void) {
        var a = address(kAudioHardwarePropertyDevices)
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &a, .main) { _, _ in changed() }
    }
}

/// Son anti-veille : force en %, et aigu (19 kHz) ou grave (20 Hz).
struct Signal: Equatable { var level: Double; var high: Bool }

/// Garde-fou anti-veille : joue en continu un son inaudible sur les sorties choisies.
final class Speakers {
    /// État partagé avec le fil audio, qui ne doit ni allouer ni attendre.
    final class Tone {
        let rate: Double
        var target: Double, high: Bool, wantedHigh: Bool
        private(set) var level = 0.0, frames = 0
        private var phase = 0.0

        init(rate: Double, signal: Signal) {
            self.rate = rate
            (target, high, wantedHigh) = (signal.level / 100, signal.high, signal.high)
        }

        func next() -> Float {
            // Fondu d'une demi-seconde environ : pas de « ploc ». Le changement de fréquence attend le silence.
            let goal = high == wantedHigh ? target : 0
            let step = 1 / rate
            level = level < goal ? min(goal, level + step) : max(goal, level - step)
            if level == 0 { high = wantedHigh; phase = 0 }
            phase += (high ? min(19000, rate * 0.45) : 20) / rate
            if phase >= 1 { phase -= 1 }
            frames &+= 1
            return Float(sin(2 * .pi * phase) * level)
        }

        func fill(_ list: UnsafeMutablePointer<AudioBufferList>) {
            let buffers = UnsafeMutableAudioBufferListPointer(list)
            guard let first = buffers.first, first.mNumberChannels > 0 else { return }
            let count = Int(first.mDataByteSize) / 4 / Int(first.mNumberChannels)
            for f in 0..<count {
                let sample = next()
                for b in buffers {
                    let channels = Int(b.mNumberChannels)
                    guard let data = b.mData?.assumingMemoryBound(to: Float.self), (f + 1) * channels * 4 <= Int(b.mDataByteSize) else { continue }
                    for c in 0..<channels { data[f * channels + c] = sample }
                }
            }
        }
    }

    private final class Stream {
        let device: AudioObjectID, proc: AudioDeviceIOProcID, tone: Tone
        var frames = 0, checkedAt = Date()
        init(_ d: AudioObjectID, _ p: @escaping AudioDeviceIOProcID, _ t: Tone) { (device, proc, tone) = (d, p, t) }

        // Un flux peut se figer après une mise en veille du Mac.
        var stalled: Bool {
            guard Date().timeIntervalSince(checkedAt) > 2 else { return false }
            defer { (frames, checkedAt) = (tone.frames, Date()) }
            return tone.frames == frames
        }

        func stop() { AudioDeviceStop(device, proc); AudioDeviceDestroyIOProcID(device, proc) }
    }

    private var streams: [String: Stream] = [:]

    /// Aligne les sons joués sur la liste voulue ; renvoie les sorties où c'est impossible.
    @discardableResult func apply(_ wanted: [String: Signal]) -> [String] {
        for (uid, s) in streams {
            if let signal = wanted[uid], Audio.find(uid) == s.device, Audio.rate(s.device) == s.tone.rate, !s.stalled {
                s.tone.target = signal.level / 100
                s.tone.wantedHigh = signal.high
                continue
            }
            streams[uid] = nil
            s.tone.target = 0
            DispatchQueue.global().asyncAfter(deadline: .now() + 0.7) { s.stop() } // laisse finir le fondu
        }
        return wanted.filter { streams[$0.key] == nil }.compactMap { uid, signal in
            guard let device = Audio.find(uid), case let rate = Audio.rate(device), rate > 0 else { return uid }
            let tone = Tone(rate: rate, signal: signal)
            var proc: AudioDeviceIOProcID?
            guard AudioDeviceCreateIOProcIDWithBlock(&proc, device, nil, { _, _, _, output, _ in tone.fill(output) }) == noErr, let proc else { return uid }
            guard AudioDeviceStart(device, proc) == noErr else { AudioDeviceDestroyIOProcID(device, proc); return uid }
            streams[uid] = Stream(device, proc, tone)
            return nil
        }
    }
}
