import ClauntrolCore
import SwiftUI

struct PopoverView: View {
    @ObservedObject var model: AppModel
    @State private var showIdle: Bool
    @State private var showSnoozed: Bool
    /// Measured height of the session list. A scroll view has no height of its own, and
    /// the menu bar window collapses it to nothing unless it is given one.
    @State private var listHeight: CGFloat = 200

    init(model: AppModel, showIdle: Bool = false, showSnoozed: Bool = false) {
        self.model = model
        _showIdle = State(initialValue: showIdle)
        _showSnoozed = State(initialValue: showSnoozed)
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
                    collapsible("Idle", .idle, tint: .gray, expanded: $showIdle)
                    collapsible("Snoozed", .snoozed, tint: .purple, expanded: $showSnoozed)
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
        .onAppear { model.refreshSessions() }
    }

    // MARK: Limits

    @ViewBuilder private var limits: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let usage = model.usage {
                ForEach(usage.windows) { LimitRow(window: $0, now: model.now) }
                if let extra = usage.extraUsage { LimitRow(window: extra, now: model.now) }
            } else if model.connected {
                Text("Limits appear after your next message in a Claude Code session that shows a status line (the terminal or an editor). Desktop-app sessions don't run one.")
                    .foregroundStyle(.secondary).font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if !model.connected {
                VStack(alignment: .leading, spacing: 6) {
                    Text("To show your plan limits, Clauntrol reads what Claude Code passes to its status line. Connecting adds Clauntrol as the status line in ~/.claude/settings.json and keeps any status line you already have.")
                        .font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Button("Connect to Claude Code") { model.connectToClaudeCode() }
                        .controlSize(.small)
                }
            }
            if let problem = model.connectProblem {
                Label(problem, systemImage: "exclamationmark.triangle")
                    .font(.caption).foregroundStyle(.secondary)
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
                ForEach(rows) { rowView($0, tint: tint) }
            }
        }
    }

    @ViewBuilder private func collapsible(_ title: String, _ group: SessionGroup, tint: Color,
                                          expanded: Binding<Bool>) -> some View {
        let rows = model.rows.filter { $0.group == group }
        if !rows.isEmpty {
            VStack(alignment: .leading, spacing: 2) {
                Button { expanded.wrappedValue.toggle() } label: {
                    HStack(spacing: 4) {
                        header("\(title) (\(rows.count))")
                        Image(systemName: expanded.wrappedValue ? "chevron.down" : "chevron.right")
                            .font(.caption2).foregroundStyle(.secondary)
                        Spacer()
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                if expanded.wrappedValue {
                    ForEach(rows) { rowView($0, tint: tint) }
                }
            }
        }
    }

    private func rowView(_ row: SessionRow, tint: Color) -> some View {
        SessionRowView(row: row, tint: tint, now: model.now,
                       open: { model.open($0) },
                       snooze: { model.snooze($0, hours: $1) },
                       wake: { model.wake($0) })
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
            Button("Refresh") { model.refreshSessions() }
            Menu {
                Toggle("Launch at login", isOn: Binding(get: { model.launchAtLogin },
                                                        set: { model.setLaunchAtLogin($0) }))
                if model.connected {
                    Button("Disconnect from Claude Code") { model.disconnectFromClaudeCode() }
                        .help("Removes Clauntrol from Claude Code's status line and puts back the one you had before.")
                }
                Divider()
                Button("Made by Less Work") { NSWorkspace.shared.open(URL(string: "https://less-work.com")!) }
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
    var snooze: (SessionRow, Int) -> Void = { _, _ in }
    var wake: (SessionRow) -> Void = { _ in }
    @State private var hovering = false

    var body: some View {
        HStack(alignment: .top, spacing: 2) {
            openButton
            if row.group == .needsYou {
                Menu {
                    Section("Snooze") {
                        ForEach(Snoozing.choices, id: \.self) { hours in
                            Button("For \(hours) hours") { snooze(row, hours) }
                        }
                    }
                } label: {
                    Image(systemName: "moon.zzz")
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .padding(.top, 5)
                .opacity(hovering ? 1 : 0.45)
                .help("Snooze: hide from Needs you and the menu bar count for a while")
            } else if row.group == .snoozed {
                Button { wake(row) } label: { Image(systemName: "bell") }
                    .buttonStyle(.borderless)
                    .padding(.top, 5)
                    .opacity(hovering ? 1 : 0.45)
                    .help("Wake now: move back to Needs you")
            }
        }
        .onHover { hovering = $0 }
    }

    private var openButton: some View {
        Button { open(row) } label: {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Circle().fill(tint).frame(width: 7, height: 7).alignmentGuide(.firstTextBaseline) { $0[.bottom] + 2 }
                VStack(alignment: .leading, spacing: 1) {
                    HStack(alignment: .firstTextBaseline) {
                        Text(row.title).font(.callout.weight(.medium)).lineLimit(1)
                        Spacer(minLength: 6)
                        if let until = row.snoozedUntil {
                            Text("until \(until.formatted(date: until.timeIntervalSince(now) > 20 * 3600 ? .abbreviated : .omitted, time: .shortened))")
                                .font(.caption2).foregroundStyle(.tertiary)
                        } else if let last = row.lastActivity, row.group != .working {
                            Text(ago(last, now: now)).font(.caption2).foregroundStyle(.tertiary)
                        }
                    }
                    if !row.detail.isEmpty {
                        Text(row.detail).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                            .multilineTextAlignment(.leading)
                    }
                    ForEach(Array(row.etas.enumerated()), id: \.offset) { _, eta in
                        ETALine(eta: eta, now: now)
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
        .help("Open in Claude")
    }
}

/// "⏱ ~4 min · Building pages" with a thin progress bar when the progress is known.
struct ETALine: View {
    let eta: ETAEstimate
    let now: Date

    var body: some View {
        let finished = eta.state == .finished
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 4) {
                Image(systemName: finished ? "checkmark.circle" : "timer")
                Text(ETAReader.describe(eta.state, now: now)).monospacedDigit().fontWeight(.semibold)
                Text("· \(eta.label)").lineLimit(1)
            }
            .font(.caption)
            .foregroundStyle(finished ? Color.green : overdue ? Color.orange : Color.secondary)
            if let fraction = eta.fraction, !finished {
                GeometryReader { geo in
                    ZStack(alignment: .leading) {
                        Capsule().fill(Color.primary.opacity(0.12))
                        Capsule().fill(Color.teal).frame(width: max(3, geo.size.width * fraction))
                    }
                }
                .frame(width: 140, height: 3)
            }
        }
        .padding(.top, 1)
    }

    private var overdue: Bool {
        if case .finishesAt(let date) = eta.state { return date.timeIntervalSince(now) < -60 }
        return false
    }
}
