import AppKit
import Combine
import SwiftUI

/// Reçoit la souris à la place de SwiftUI, pour que ni la liste ni la fenêtre ne prennent le geste.
struct MouseArea: NSViewRepresentable {
    var cursor: NSCursor
    var down: (NSEvent) -> Void
    var dragged: (NSEvent) -> Void
    var up: (NSEvent) -> Void = { _ in }

    final class Area: NSView {
        var area: MouseArea?
        override var mouseDownCanMoveWindow: Bool { false }
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
        override func mouseDown(with event: NSEvent) { area?.down(event) }
        override func mouseDragged(with event: NSEvent) { area?.dragged(event) }
        override func mouseUp(with event: NSEvent) { area?.up(event) }
        override func resetCursorRects() { if let area { addCursorRect(bounds, cursor: area.cursor) } }
    }

    func makeNSView(context: Context) -> Area { let v = Area(); v.area = self; return v }
    func updateNSView(_ view: Area, context: Context) { view.area = self }
}

/// Règle le volume en maintenant le clic sur une jauge de son : gauche baisse, droite augmente.
struct VolumeDrag: View {
    let percent: () -> Int?
    let set: (Int) -> Void
    @Environment(\.openGaugee) private var open
    @State private var start: (x: CGFloat, percent: Int)?

    var body: some View {
        MouseArea(cursor: .resizeLeftRight, down: { e in
            if e.clickCount == 2, let open { start = nil; open(); return }
            start = percent().map { (Mouse.location(e).x, $0) }
        }, dragged: { e in
            guard let start, let screen = NSScreen.screens.first(where: { $0.frame.insetBy(dx: -1, dy: -1).contains(Mouse.location(e)) })?.frame else { return }
            let next = Self.target(start.percent, Mouse.location(e).x - start.x, start.x - screen.minX, screen.maxX - 1 - start.x)
            if next != percent() { set(next) }
        }, up: { _ in start = nil })
    }

    /// 1 point = 1 %, ou davantage si le bord de l'écran est trop proche pour atteindre 0 ou 100 %.
    static func target(_ start: Int, _ moved: Double, _ left: Double, _ right: Double) -> Int {
        let range = Double(moved < 0 ? start : 100 - start), room = moved < 0 ? left : right
        return Int(min(max((Double(start) + moved * max(1, range / max(1, room))).rounded(), 0), 100))
    }
}

enum Mouse {
    static var simulated = false // les tests envoient leurs propres clics, sans déplacer la souris

    // La vraie position, car la fenêtre bouge pendant le geste.
    static func location(_ e: NSEvent) -> NSPoint {
        simulated ? e.window?.convertPoint(toScreen: e.locationInWindow) ?? .zero : NSEvent.mouseLocation
    }
}

private struct OpenKey: EnvironmentKey { static let defaultValue: (() -> Void)? = nil }
extension EnvironmentValues {
    /// Double-clic sur l'indicateur ; absent dans la fenêtre et le volet.
    var openGaugee: (() -> Void)? { get { self[OpenKey.self] } set { self[OpenKey.self] = newValue } }
}

/// Donne à un texte sa largeur naturelle, sans dépasser la limite : il finit alors par « … ».
struct Capped: Layout {
    let width: CGFloat

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let size = subviews.first?.sizeThatFits(.unspecified) ?? .zero
        return CGSize(width: min(size.width.rounded(.up), width), height: size.height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        subviews.first?.place(at: bounds.origin, proposal: ProposedViewSize(bounds.size))
    }
}

struct OverlayView: View {
    @ObservedObject var model: AppModel
    let mouse: MouseArea

    var body: some View {
        let layout = model.settings.vertical ? AnyLayout(VStackLayout(alignment: .leading, spacing: 4)) : AnyLayout(HStackLayout(spacing: 14))
        layout {
            ForEach(model.overlayRows) { device in
                HStack(spacing: 7) {
                    Group {
                        // Un nom court distingue les services et leurs périodes.
                        if let label = device.label { Text(label).font(.system(size: 12)).fixedSize() }
                        else { Image(systemName: model.icon(device)).font(.system(size: 12)).frame(width: 18) }
                    }
                    .foregroundColor(.white).allowsHitTesting(false)
                    if model.settings.names, device.label == nil {
                        Capped(width: model.settings.nameWidth) { Text(device.name).font(.system(size: 12)).lineLimit(1).truncationMode(.tail) }
                            .foregroundColor(.white).allowsHitTesting(false).accessibilityHidden(true) // déjà lu avec la jauge
                    }
                    if model.settings.vertical { Spacer(minLength: 0).allowsHitTesting(false) }
                    GaugeInfo(model: model, device: device, stroke: .white.opacity(0.7), size: 12, tinted: true)
                }
            }
            ForEach(model.overlayAgents) { agent in
                HStack(spacing: 7) {
                    Circle().fill(agent.color).frame(width: 8, height: 8)
                    Text(agent.shortName).font(.system(size: 12)).foregroundColor(.white).fixedSize()
                }
                .allowsHitTesting(false)
                .accessibilityElement(children: .combine)
            }
            // Un rappel seulement : il ne fait pas apparaître à lui seul un indicateur vide.
            if let update = model.update {
                HStack(spacing: 5) {
                    Image(systemName: "arrow.down.circle.fill")
                    Text("MàJ").fontWeight(.semibold).fixedSize()
                }
                .font(.system(size: 12)).foregroundColor(Color(red: 0.30, green: 0.64, blue: 0.94))
                .allowsHitTesting(false)
                .accessibilityElement(children: .ignore)
                .accessibilityLabel("Gaugee \(update.version) est disponible")
            }
        }
        .fixedSize()
        .padding(.horizontal, 11).padding(.vertical, 6)
        .background {
            RoundedRectangle(cornerRadius: 13).fill(Color(red: 0.11, green: 0.11, blue: 0.13).opacity(0.9))
                .overlay(RoundedRectangle(cornerRadius: 13).strokeBorder(.white.opacity(0.2), lineWidth: 1)).allowsHitTesting(false)
        }
        .background(mouse)
    }
}

/// Indicateur toujours au premier plan, déplaçable à la souris, qui ne prend jamais la main à l'app en cours.
@MainActor
final class OverlayPanel: NSPanel {
    private let model: AppModel
    private let open: () -> Void
    private var grabbed: (start: NSPoint, offset: NSPoint)?, moved = false
    private var watching: Set<AnyCancellable> = []
    private var host: NSHostingView<AnyView>!

    init(model: AppModel, open: @escaping () -> Void) {
        (self.model, self.open) = (model, open)
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        title = "Gaugee – indicateur"
        level = .statusBar
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        (isOpaque, backgroundColor, hasShadow, hidesOnDeactivate, isReleasedWhenClosed) = (false, .clear, false, false, false)
        let mouse = MouseArea(cursor: .openHand, down: { [weak self] e in self?.grab(e) }, dragged: { [weak self] e in self?.drag(e) }, up: { [weak self] _ in self?.grabbed = nil })
        host = NSHostingView(rootView: AnyView(OverlayView(model: model, mouse: mouse).environment(\.openGaugee, open)))
        contentView = host
        // objectWillChange précède le changement : on place la fenêtre au tour suivant.
        model.objectWillChange.receive(on: DispatchQueue.main).sink { [weak self] _ in self?.refresh() }.store(in: &watching)
        refresh()
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }

    static func target(_ s: Settings) -> NSScreen {
        NSScreen.screens.first { $0.identifier == s.screen } ?? NSScreen.screens.first ?? NSScreen()
    }

    func refresh() {
        alphaValue = model.settings.opacity
        guard !(model.overlayRows.isEmpty && model.overlayAgents.isEmpty), !NSScreen.screens.isEmpty else { orderOut(nil); return }
        host.layoutSubtreeIfNeeded()
        place()
        if !isVisible { orderFrontRegardless() }
    }

    private func place() {
        let s = model.settings, area = Self.target(s).visibleFrame, size = host.fittingSize
        let x = area.minX + s.margin + (area.width - 2 * s.margin - size.width) * s.x
        let y = area.maxY - s.margin - size.height - (area.height - 2 * s.margin - size.height) * s.y
        let next = NSRect(x: x.rounded(), y: y.rounded(), width: size.width, height: size.height)
        if next != frame { setFrame(next, display: true) }
    }

    private func grab(_ e: NSEvent) {
        if e.clickCount == 2 { grabbed = nil; open(); return }
        let at = Mouse.location(e)
        grabbed = (at, NSPoint(x: at.x - frame.minX, y: frame.maxY - at.y))
        moved = false
    }

    private func drag(_ e: NSEvent) {
        guard let g = grabbed else { return }
        let at = Mouse.location(e)
        // Un simple clic qui tremble ne déplace rien.
        if !moved, abs(at.x - g.start.x) < 4, abs(at.y - g.start.y) < 4 { return }
        moved = true
        guard let screen = NSScreen.screens.first(where: { $0.frame.insetBy(dx: -1, dy: -1).contains(at) }) else { return }
        let area = screen.visibleFrame, margin = model.settings.margin
        var s = model.settings
        s.screen = screen.identifier
        s.x = Self.snap(at.x - g.offset.x - area.minX - margin, area.width - 2 * margin - frame.width)
        s.y = Self.snap(area.maxY - (at.y + g.offset.y) - margin, area.height - 2 * margin - frame.height)
        model.settings = s
        place()
    }

    /// Position dans la place disponible → fraction de 0 à 1, collée au bord à moins de 24 points.
    nonisolated static func snap(_ at: Double, _ room: Double) -> Double { at <= 24 || room <= 0 ? 0 : at >= room - 24 ? 1 : at / room }
}
