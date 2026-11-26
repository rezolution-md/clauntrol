import AppKit
import Foundation
import ClauntrolCore
import SwiftUI

let arguments = CommandLine.arguments

if arguments.contains("--statusline") {
    // Run by Claude Code as its status line command: save the plan limits it passes in, then
    // show whatever status line the user had before (or nothing).
    let input = FileHandle.standardInput.readDataToEndOfFile()
    StatusLineLimits.record(statusLineInput: input)
    if let previous = ClaudeSettings().previousCommand() {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", previous]
        let stdin = Pipe()
        process.standardInput = stdin
        process.standardOutput = FileHandle.standardOutput
        process.standardError = FileHandle.standardError
        if (try? process.run()) != nil {
            stdin.fileHandleForWriting.write(input)
            try? stdin.fileHandleForWriting.close()
            process.waitUntilExit()
            exit(process.terminationStatus)
        }
    }
    exit(0)
}

if arguments.contains("--connect") || arguments.contains("--disconnect") {
    // The same as the popover's Connect / Disconnect, from a terminal.
    let settings = ClaudeSettings()
    do {
        if arguments.contains("--connect") {
            try settings.connect(executable: Bundle.main.executablePath ?? CommandLine.arguments[0])
            print("Connected: Clauntrol is now Claude Code's status line (\(settings.settingsFile.path)).")
            if let previous = settings.previousCommand() { print("Your previous status line (\(previous)) still shows; Clauntrol runs it.") }
        } else {
            try settings.disconnect()
            print("Disconnected: your previous status line is back.")
        }
        exit(0)
    } catch {
        print("couldn't update Claude Code's settings.json: \(error)")
        exit(1)
    }
}

if arguments.contains("--dump") {
    let reader = SessionReader(liveDir: Paths.live, desktopDir: Paths.desktop, etaDir: ETAReader.directory)
    let saved = UserDefaults.standard.data(forKey: "snoozes")
        .flatMap { try? JSONDecoder().decode([String: Snooze].self, from: $0) } ?? [:]
    for row in Snoozing.apply(reader.load(), snoozes: saved, now: Date()).rows {
        print("[\(row.group)\(row.backgroundJobs > 0 ? " +\(row.backgroundJobs) job" : "")] \(row.title) (\(row.folder))\(row.detail.isEmpty ? "" : " — \(row.detail)")")
        for eta in row.etas { print("    eta: \(ETAReader.describe(eta.state, now: Date())) — \(eta.label)") }
    }
    print("connected to Claude Code's status line:", ClaudeSettings().isConnected() ? "yes" : "no")
    if let usage = StatusLineLimits.read() {
        for w in usage.windows {
            print("\(w.label): \(Int(w.percent.rounded()))%  resets in \(resetText(w.resetsAt, now: Date()))")
        }
        print("limits from Claude Code's status line, \(Int(Date().timeIntervalSince(usage.fetchedAt) / 60)) min ago")
    } else {
        print("no limits yet: they arrive with a Claude Code status line update")
    }
    exit(0)
}

if let index = arguments.firstIndex(of: "--snapshot"), arguments.count > index + 1 {
    // Renders the popover and the menu bar item to PNG files, for checking the look without the screen.
    let app = NSApplication.shared
    app.setActivationPolicy(.accessory)
    let demo = arguments.contains("--demo")
    let model = AppModel(demo: demo)
    if !demo { try? await Task.sleep(nanoseconds: 5_000_000_000) }

    func png(_ view: NSView, to path: String) {
        let window = NSWindow(contentRect: NSRect(origin: NSPoint(x: -20000, y: -20000), size: view.fittingSize),
                              styleMask: .borderless, backing: .buffered, defer: false)
        window.backgroundColor = .windowBackgroundColor
        window.contentView = view
        window.orderFrontRegardless()
        view.layoutSubtreeIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.5))
        guard let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
        view.cacheDisplay(in: view.bounds, to: rep)
        try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: path))
        window.orderOut(nil)
    }
    let base = arguments[index + 1]
    // The menu bar window sizes itself to the view's ideal size, so report that too.
    let probe = NSHostingController(rootView: PopoverView(model: model, showIdle: false))
    probe.sizingOptions = [.preferredContentSize]
    probe.view.layoutSubtreeIfNeeded()
    RunLoop.main.run(until: Date().addingTimeInterval(0.5))
    print("ideal size:", probe.preferredContentSize, "intrinsic:", probe.view.intrinsicContentSize)
    png(NSHostingView(rootView: PopoverView(model: model, showIdle: true, showSnoozed: true)
        .background(Color(nsColor: .windowBackgroundColor))), to: base + "-popover.png")
    let label = HStack(spacing: 4) {
        Image(nsImage: StatusImage.make(percent: model.usage?.headline?.percent,
                                        text: model.menuBaseTitle, needsYou: model.needsYouCount))
    }.padding(6).background(Color(nsColor: .windowBackgroundColor))
    png(NSHostingView(rootView: label), to: base + "-menubar.png")
    print("menu bar title:", model.menuTitle)
    exit(0)
}

if let index = arguments.firstIndex(of: "--selfcheck"), arguments.count > index + 1 {
    // Runs the real menu bar app, clicks its own menu bar item, and saves what the popover shows.
    let path = arguments[index + 1]
    DispatchQueue.main.asyncAfter(deadline: .now() + 5) {
        let button = NSApp.windows.compactMap { $0.contentView?.firstDescendant(NSStatusBarButton.self) }.first
        // Where the menu bar item is on screen (top-left origin), for a screenshot of it.
        if let frame = button?.window?.frame, let screen = NSScreen.screens.first {
            print("menu bar item:", Int(frame.minX), Int(screen.frame.maxY - frame.maxY), Int(frame.width), Int(frame.height))
        }
        button?.performClick(nil)
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) {
            let popover = NSApp.windows.filter { $0.isVisible && $0.frame.height > 60 }.max { $0.frame.height < $1.frame.height }
            if let view = popover?.contentView, let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) {
                view.cacheDisplay(in: view.bounds, to: rep)
                try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: path))
                print("popover size:", view.bounds.size, "button found:", button != nil)
            } else {
                print("no popover window; button found:", button != nil, NSApp.windows.map { "\(type(of: $0)) \($0.frame.size)" })
            }
            exit(0)
        }
    }
}

ClauntrolApp.main()

extension NSView {
    func firstDescendant<T: NSView>(_ type: T.Type) -> T? {
        if let match = self as? T { return match }
        for child in subviews { if let match = child.firstDescendant(type) { return match } }
        return nil
    }
}
