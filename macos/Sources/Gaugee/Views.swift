import SwiftUI

/// Jauge en forme de pile, partagée par les trois vues.
struct Gauge: View {
    let percent: Int, color: Color, tip: Bool, stroke: Color

    var body: some View {
        HStack(spacing: 1) {
            RoundedRectangle(cornerRadius: 4).strokeBorder(stroke, lineWidth: 1.2).frame(width: 28, height: 13)
                .overlay(alignment: .leading) {
                    RoundedRectangle(cornerRadius: 2).fill(color).frame(width: 23 * CGFloat(percent) / 100, height: 8).padding(.leading, 2.5)
                }
            Capsule().fill(stroke).frame(width: 2, height: 5).opacity(tip ? 1 : 0) // garde sa place : les jauges restent alignées
        }
    }
}

/// Jauge et pourcentage ; pour une sortie audio, clic maintenu puis glisser règle le volume.
struct GaugeInfo: View {
    @ObservedObject var model: AppModel
    let device: Device
    var stroke = Color.secondary, size = 13.0, tinted = false

    var body: some View {
        if let percent = model.percent(device) {
            HStack(spacing: 5) {
                if device.battery?.charging == true { Image(systemName: "bolt.fill").font(.system(size: 10)).foregroundColor(model.color(device)) }
                Gauge(percent: percent, color: model.color(device), tip: !device.isSound && !device.isQuota, stroke: stroke)
                // Réserve la place de la valeur la plus large : l'indicateur ne change pas de taille.
                Text("100 %").hidden().overlay(alignment: .trailing) {
                    Text("\(percent) %").foregroundColor(tinted ? model.color(device) : .primary).fixedSize()
                }
                .font(.system(size: size, weight: .semibold).monospacedDigit())
            }
            .allowsHitTesting(false)
            .overlay {
                if device.isSound { VolumeDrag(percent: { model.percent(device) }, set: { model.setVolume(device, $0) }) }
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel("\(device.label ?? device.name) \(percent) %")
        }
    }
}

struct DeviceInfo: View {
    @ObservedObject var model: AppModel
    let device: Device

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: model.icon(device)).font(.system(size: 17)).frame(width: 24)
            VStack(alignment: .leading, spacing: 2) {
                Text(device.name).fontWeight(.semibold).lineLimit(1).truncationMode(.tail).help(device.name)
                Text(model.details(device)).font(.system(size: 11)).foregroundColor(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 8)
            GaugeInfo(model: model, device: device)
        }
    }
}

/// Point d'un agent. Au travail, une onde s'en échappe ; en attente, ou si macOS est réglé pour réduire les animations, il reste fixe.
struct AgentDot: View {
    let agent: Agent
    let size: CGFloat
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        Circle().fill(agent.color).frame(width: size, height: size)
            .background {
                if !agent.waiting && !reduceMotion {
                    TimelineView(.animation(minimumInterval: 1 / 30)) { context in
                        let wave = Self.wave(at: context.date)
                        Circle().fill(agent.color).scaleEffect(wave.scale).opacity(wave.opacity)
                    }
                }
            }
    }

    /// Une onde toutes les 1,5 seconde : elle grandit en s'effaçant.
    nonisolated static func wave(at date: Date) -> (scale: Double, opacity: Double) {
        let progress = date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 1.5) / 1.5
        return (1 + 1.2 * progress, 0.7 * (1 - progress))
    }
}

struct AgentInfo: View {
    let agent: Agent

    var body: some View {
        HStack(spacing: 12) {
            AgentDot(agent: agent, size: 10).frame(width: 24)
            VStack(alignment: .leading, spacing: 2) {
                Text(agent.name).fontWeight(.semibold).lineLimit(1).truncationMode(.tail).help(agent.name)
                Text(agent.details).font(.system(size: 11)).foregroundColor(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
    }
}

struct MainView: View {
    @ObservedObject var model: AppModel
    private static let cells = ["En haut à gauche", "En haut au centre", "En haut à droite", "Au milieu à gauche", "Au centre", "Au milieu à droite",
                                "En bas à gauche", "En bas au centre", "En bas à droite"]

    var body: some View {
        VStack(spacing: 0) {
            List {
                Section {
                    note(model.status)
                    ForEach(model.devices) { device in
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                DeviceInfo(model: model, device: device)
                                if model.percent(device) != nil { check(device) }
                            }
                            if let output = device.output { awake(output) }
                        }
                        .padding(.vertical, 5)
                    }
                    .onMove(perform: model.move)
                } header: { title("Périphériques") }

                Section {
                    note(model.subscriptionStatus)
                    ForEach(model.subscriptions) { device in
                        HStack {
                            DeviceInfo(model: model, device: device)
                            if device.signIn {
                                Button("Se connecter") { model.signIn(device) }.disabled(model.signingIn.contains(device.id))
                                    .accessibilityLabel("Se connecter à \(device.name)")
                            }
                            if device.battery != nil { check(device) }
                        }
                        .padding(.vertical, 5)
                    }
                    Text("Pas encore lisibles ici, à voir sur le web : [Gemini](https://gemini.google.com/), [Cursor](https://cursor.com/dashboard/usage), [Grok Bot](https://grok.com/dashboard).")
                        .font(.system(size: 11)).foregroundColor(.secondary)
                } header: { title("Abonnements") }

                Section {
                    Toggle("Afficher les agents Claude Code au travail", isOn: $model.settings.agents).toggleStyle(.checkbox)
                        .help("Dans l'indicateur et le volet. Point vert animé : au travail ; point orange : vous attend.")
                    if !model.agentStatus.isEmpty { note(model.agentStatus) }
                } header: { title("Agents IA") }

                Section { indicator } header: { title("Indicateur à l'écran") }

                Section {
                    Toggle("Ouvrir à la connexion", isOn: Binding(get: { model.launchAtLogin }, set: { model.launchAtLogin = $0 }))
                } header: { title("Démarrage") }

                Section {
                    HStack {
                        VStack(alignment: .leading, spacing: 4) {
                            Toggle("Installer automatiquement les mises à jour", isOn: $model.settings.autoUpdate).toggleStyle(.checkbox)
                                .help("Gaugee redémarre alors tout seul, quand cette fenêtre est fermée.")
                            note(model.updateStatus)
                        }
                        Spacer()
                        Button(model.updateAction ?? "Rechercher") { if model.update == nil { model.checkUpdates() } else { model.installUpdate() } }
                            .disabled(model.updating)
                    }
                } header: { title("Mises à jour") }
            }
            .listStyle(.inset)
            Text("Gaugee " + Subscriptions.version).font(.system(size: 11)).foregroundColor(.secondary).padding(.vertical, 6)
        }
        .frame(minWidth: 460, idealWidth: 540, minHeight: 420, idealHeight: 780)
    }

    private func title(_ text: String) -> some View {
        Text(text).font(.system(size: 17, weight: .semibold)).foregroundColor(.primary).padding(.top, 10).padding(.bottom, 2)
    }

    private func note(_ text: String) -> some View {
        Text(text).font(.system(size: 12)).foregroundColor(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func check(_ device: Device) -> some View {
        let label = device.isSound ? "Afficher le volume de \(device.name) dans l'indicateur" : "Afficher \(device.label ?? device.name) dans l'indicateur"
        return Toggle(label, isOn: Binding(get: { model.isShown(device) }, set: { model.setShown(device, $0) }))
            .labelsHidden().toggleStyle(.checkbox).help(label)
    }

    @ViewBuilder private func awake(_ output: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Toggle("Empêcher la mise en veille", isOn: Binding(
                get: { model.settings.awake.contains(output) },
                set: { if $0 { model.settings.awake.insert(output) } else { model.settings.awake.remove(output) } }))
                .toggleStyle(.checkbox)
                .help("Joue en continu un son normalement inaudible pour que les enceintes restent allumées. Le Mac ne se mettra pas en veille tout seul pendant ce temps.")
            if model.settings.awake.contains(output) {
                Picker("Type de signal", selection: Binding(
                    get: { model.settings.highTone.contains(output) },
                    set: { if $0 { model.settings.highTone.insert(output) } else { model.settings.highTone.remove(output) } })) {
                    Text("Très grave (20 Hz)").tag(false)
                    Text("Très aigu (19 kHz)").tag(true)
                }
                .help("L'aigu convient mieux aux petites enceintes, mais des enfants ou des animaux peuvent l'entendre.")
                slider("Force du signal", Binding(get: { model.settings.awakeLevel(output) }, set: { model.settings.awakeLevels[output] = $0.rounded() }), 2...40, "%")
                    .help("Augmentez si les enceintes s'endorment quand même, baissez si vous entendez quelque chose.")
            }
        }
        .padding(.leading, 36)
    }

    private func slider(_ label: String, _ value: Binding<Double>, _ range: ClosedRange<Double>, _ unit: String) -> some View {
        HStack {
            Text(label).frame(width: 150, alignment: .leading)
            Slider(value: value, in: range) { Text(label) }.labelsHidden()
            Text("\(Int(value.wrappedValue.rounded())) \(unit)").monospacedDigit().frame(width: 48, alignment: .trailing)
        }
    }

    @ViewBuilder private var indicator: some View {
        Toggle("Afficher l'indicateur au premier plan", isOn: $model.settings.overlayEnabled).toggleStyle(.checkbox)
        Group {
            Picker("Écran", selection: Binding(get: { OverlayPanel.target(model.settings).identifier }, set: { model.settings.screen = $0 })) {
                ForEach(model.screens, id: \.identifier) { s in
                    Text(verbatim: "\(s.localizedName) · \(Int(s.frame.width)) × \(Int(s.frame.height))").tag(s.identifier)
                }
            }
            HStack(alignment: .center) {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Emplacement")
                    Text("Ou glissez l'indicateur à la souris.").font(.system(size: 11)).foregroundColor(.secondary)
                }
                Spacer()
                VStack(spacing: 4) {
                    ForEach(0..<3) { row in
                        HStack(spacing: 4) {
                            ForEach(0..<3) { column in cell(row * 3 + column) }
                        }
                    }
                }
            }
            slider("Marge avec les bords", $model.settings.margin, 0...60, "px")
            Picker("Disposition", selection: $model.settings.vertical) {
                Text("Horizontale").tag(false)
                Text("Verticale").tag(true)
            }
            .pickerStyle(.radioGroup).horizontalRadioGroupLayout()
            Toggle("Afficher le nom des appareils", isOn: $model.settings.names).toggleStyle(.checkbox)
            slider("Longueur maximale", Binding(get: { model.settings.nameWidth }, set: { model.settings.nameWidth = $0.rounded() }), 40...300, "px")
                .help("Un nom plus long est coupé et finit par « … ».").disabled(!model.settings.names)
            slider("Opacité", Binding(get: { model.settings.opacity * 100 }, set: { model.settings.opacity = $0 / 100 }), 20...100, "%")
        }
        .disabled(!model.settings.overlayEnabled)
    }

    private func cell(_ i: Int) -> some View {
        let selected = model.settings.cell == i
        return Button {
            (model.settings.x, model.settings.y) = (Double(i % 3) / 2, Double(i / 3) / 2)
        } label: {
            RoundedRectangle(cornerRadius: 4).fill(selected ? Color.accentColor : Color.secondary.opacity(0.35)).frame(width: 32, height: 20)
        }
        .buttonStyle(.plain).help(Self.cells[i]).accessibilityLabel(Self.cells[i]).accessibilityAddTraits(selected ? .isSelected : [])
    }
}

/// Volet ouvert depuis la barre des menus.
struct FlyoutView: View {
    @ObservedObject var model: AppModel
    let open: () -> Void, quit: () -> Void

    var body: some View {
        VStack(spacing: 0) {
            if model.gauges.isEmpty && model.agents.isEmpty { Text(model.status).foregroundColor(.secondary).padding(16) }
            ScrollView {
                VStack(spacing: 14) {
                    ForEach(model.agents) { AgentInfo(agent: $0) }
                    ForEach(model.gauges) { DeviceInfo(model: model, device: $0) }
                }
                .padding(16)
            }
            .frame(height: min(CGFloat(model.gauges.count + model.agents.count) * 52 + 24, 480))
            Divider()
            HStack {
                Button("Ouvrir", action: open)
                if let action = model.updateAction { Button(action) { model.installUpdate() }.disabled(model.updating) }
                Spacer()
                Button("Quitter", action: quit)
            }
            .padding(12)
        }
        .frame(width: 340)
    }
}
