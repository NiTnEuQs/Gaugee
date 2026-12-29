import AppKit
import SwiftUI

signal(SIGPIPE, SIG_IGN) // un outil qui se ferme trop tôt ne doit pas fermer Gaugee

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private let model = AppModel(settings: .load())
    private var window: NSWindow!, overlay: OverlayPanel!, item: NSStatusItem!
    private let flyout = NSPopover()

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = Self.menu()
        window = Self.makeWindow(model)
        window.delegate = self
        overlay = OverlayPanel(model: model) { [weak self] in self?.showMain() }

        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "battery.100.bolt", accessibilityDescription: "Gaugee")
        item.button?.toolTip = "Gaugee " + Subscriptions.version
        item.button?.target = self
        item.button?.action = #selector(toggleFlyout)
        flyout.behavior = .transient
        flyout.contentViewController = NSHostingController(rootView: FlyoutView(model: model, open: { [weak self] in self?.showMain() }, quit: { NSApp.terminate(nil) }))

        model.start()
        // Lancé à l'ouverture de session, ou après une mise à jour automatique : seulement l'icône et l'indicateur.
        let event = NSAppleEventManager.shared().currentAppleEvent
        if !CommandLine.arguments.contains("--tray"), event?.paramDescriptor(forKeyword: keyAEPropData)?.enumCodeValue != keyAELaunchedAsLogInItem { showMain() }
    }

    static func makeWindow(_ model: AppModel) -> NSWindow {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 540, height: 780), styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.title = "Gaugee"
        window.isReleasedWhenClosed = false
        window.contentView = NSHostingView(rootView: MainView(model: model))
        window.center()
        return window
    }

    private static func menu() -> NSMenu {
        let bar = NSMenu(), app = NSMenu(), appItem = NSMenuItem()
        app.addItem(withTitle: "Fermer la fenêtre", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        app.addItem(.separator())
        app.addItem(withTitle: "Quitter Gaugee", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = app
        bar.addItem(appItem)
        return bar
    }

    private func showMain() {
        flyout.performClose(nil)
        model.windowOpen = true
        NSApp.setActivationPolicy(.regular)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        model.readSubscriptions()
    }

    // Fermer la fenêtre laisse l'app dans la barre des menus ; « Quitter » est dans le volet.
    func windowWillClose(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
        model.windowOpen = false
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool { showMain(); return false }

    @objc private func toggleFlyout() {
        guard let button = item.button else { return }
        if flyout.isShown { flyout.performClose(nil); return }
        flyout.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        flyout.contentViewController?.view.window?.makeKey()
    }
}

MainActor.assumeIsolated {
    let app = NSApplication.shared
    if CommandLine.arguments.contains("--selftest") { SelfTest.run() }
    let delegate = AppDelegate()
    app.delegate = delegate
    app.run()
}
