import ClauntrolCore
import SwiftUI

struct PopoverView: View {
    @ObservedObject var model: AppModel
    @State private var showIdle: Bool
    /// Measured height of the session list. A scroll view has no height of its own, and
    /// the menu bar window collapses it to nothing unless it is given one.
    @State private var listHeight: CGFloat = 200

    init(model: AppModel, showIdle: Bool = false) {
        self.model = model
        _showIdle = State(initialValue: showIdle)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            limits.padding(12)
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    section("Working now", .working, tint: .blue)
                    section("Running in background", .background, tint: .teal)
                    section("Needs you", .needsYou, tint: .orange)
                    section("Finished · not seen", .unseen, tint: .green)
                    idleSection
                    if model.rows.isEmpty {
                        Text("No open Claude Code sessions.").foregroundStyle(.secondary).font(.callout)
                    }
                }
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(GeometryReader { geo in
                    Color.clear.preference(key: ListHeightKey.self, value: geo.size.height)
                })
            }
            .onPreferenceChange(ListHeightKey.self) { listHeight = $0 }
            .frame(height: min(max(listHeight, 30), 520))
            Divider()
            footer.padding(.horizontal, 12).padding(.vertical, 8)
        }
        .frame(width: 360)
        .onAppear {
            model.refreshSessions()
            model.refreshLimits(manual: false)
        }
    }

    // MARK: Limits

    @ViewBuilder private var limits: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let usage = model.usage {
                ForEach(usage.windows) { LimitRow(window: $0, now: model.now) }
                if let extra = usage.extraUsage { LimitRow(window: extra, now: model.now) }
            } else if model.usageProblem == nil {
                Text("Loading limits…").foregroundStyle(.secondary).font(.callout)
            }
            if let problem = model.usageProblem {
                Label(problem, systemImage: "exclamationmark.triangle")
                    .font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if model.saveWarning {
                Label("Renewed login isn't saved to the Keychain yet. Keep this app open; it retries.",
                      systemImage: "key")
                    .font(.caption).foregroundStyle(.orange)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    // MARK: Sessions

    @ViewBuilder private func section(_ title: String, _ group: SessionGroup, tint: Color) -> some View {
        let rows = model.rows.filter { $0.group == group }
        if !rows.isEmpty {
            VStack(alignment: .leading, spacing: 2) {
                header("\(title) (\(rows.count))")
                ForEach(rows) { SessionRowView(row: $0, tint: tint, now: model.now) { model.open($0) } }
            }
        }
    }

    @ViewBuilder private var idleSection: some View {
        let rows = model.rows.filter { $0.group == .idle }
        if !rows.isEmpty {
            VStack(alignment: .leading, spacing: 2) {
                Button { showIdle.toggle() } label: {
                    HStack(spacing: 4) {
                        header("Idle (\(rows.count))")
                        Image(systemName: showIdle ? "chevron.down" : "chevron.right")
                            .font(.caption2).foregroundStyle(.secondary)
                        Spacer()
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                if showIdle {
                    ForEach(rows) { SessionRowView(row: $0, tint: .gray, now: model.now) { model.open($0) } }
                }
            }
        }
    }

    private func header(_ text: String) -> some View {
        Text(text.uppercased()).font(.caption2.weight(.semibold)).foregroundStyle(.secondary)
    }

    // MARK: Footer

    private var footer: some View {
        HStack(spacing: 12) {
            if let fetched = model.usage?.fetchedAt {
                Text("Limits updated \(ago(fetched, now: model.now))").font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            Button("Refresh") {
                model.refreshSessions()
                model.refreshLimits(manual: true)
            }
            Menu {
                Toggle("Launch at login", isOn: Binding(get: { model.launchAtLogin },
                                                        set: { model.setLaunchAtLogin($0) }))
                Toggle("Renew login automatically", isOn: Binding(get: { model.renewLogin },
                                                                  set: { model.setRenewLogin($0) }))
                    .help("When your Claude Code login expires, renew it and save it back to the Keychain. This replaces the login the claude command uses.")
                Divider()
                Button("Quit Clauntrol") { NSApplication.shared.terminate(nil) }
            } label: {
                Image(systemName: "ellipsis.circle")
            }
            .menuStyle(.borderlessButton)
            .fixedSize()
        }
        .controlSize(.small)
    }
}

private struct ListHeightKey: PreferenceKey {
    static let defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}

func ago(_ date: Date, now: Date) -> String {
    let seconds = Int(now.timeIntervalSince(date))
    if seconds < 60 { return "just now" }
    if seconds < 3600 { return "\(seconds / 60)m ago" }
    if seconds < 86400 { return "\(seconds / 3600)h ago" }
    return "\(seconds / 86400)d ago"
}

struct LimitRow: View {
    let window: LimitWindow
    let now: Date

    var body: some View {
        let level = Level(percent: window.percent)
        VStack(alignment: .leading, spacing: 3) {
            HStack {
                Text(window.label).font(.callout)
                Spacer()
                let reset = resetText(window.resetsAt, now: now)
                if !reset.isEmpty {
                    Text("resets in \(reset)").font(.caption).foregroundStyle(.secondary)
                }
                Text("\(Int(window.percent.rounded()))%")
                    .font(.callout.monospacedDigit().weight(.semibold))
                    .foregroundStyle(level == .normal ? Color.primary : level.color)
                    .frame(width: 44, alignment: .trailing)
            }
            // Drawn by hand: a system progress bar turns grey whenever its window is not the active one.
            GeometryReader { geo in
                ZStack(alignment: .leading) {
                    Capsule().fill(Color.primary.opacity(0.12))
                    Capsule().fill(level.color)
                        .frame(width: max(4, geo.size.width * min(max(window.percent, 0), 100) / 100))
                }
            }
            .frame(height: 5)
        }
    }
}

struct SessionRowView: View {
    let row: SessionRow
    let tint: Color
    let now: Date
    let open: (SessionRow) -> Void
    @State private var hovering = false

    var body: some View {
        Button { open(row) } label: {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Circle().fill(tint).frame(width: 7, height: 7).alignmentGuide(.firstTextBaseline) { $0[.bottom] + 2 }
                VStack(alignment: .leading, spacing: 1) {
                    HStack(alignment: .firstTextBaseline) {
                        Text(row.title).font(.callout.weight(.medium)).lineLimit(1)
                        Spacer(minLength: 6)
                        if let last = row.lastActivity, row.group != .working {
                            Text(ago(last, now: now)).font(.caption2).foregroundStyle(.tertiary)
                        }
                    }
                    if !row.detail.isEmpty {
                        Text(row.detail).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                            .multilineTextAlignment(.leading)
                    }
                    HStack(spacing: 6) {
                        Text(row.folder).font(.caption2).foregroundStyle(.tertiary)
                        if row.backgroundJobs > 0 {
                            Label(row.backgroundJobs == 1 ? "1 command running" : "\(row.backgroundJobs) commands running",
                                  systemImage: "arrow.triangle.2.circlepath")
                                .font(.caption2).foregroundStyle(.teal)
                        }
                    }
                }
            }
            .padding(.vertical, 4).padding(.horizontal, 6)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(hovering ? Color.primary.opacity(0.08) : .clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help("Open in Claude")
    }
}
