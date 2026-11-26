import AppKit
import ClauntrolCore
import SwiftUI

struct ClauntrolApp: App {
    @StateObject private var model = AppModel()

    var body: some Scene {
        MenuBarExtra {
            PopoverView(model: model)
        } label: {
            Image(nsImage: Gauge.image(percent: model.usage?.headline?.percent))
            Text(model.menuTitle)
        }
        .menuBarExtraStyle(.window)
    }
}

extension Level {
    var color: Color {
        switch self {
        case .normal: return .accentColor
        case .warn: return .orange
        case .critical: return .red
        }
    }
}

/// The ring drawn in the menu bar. It follows the menu bar's own colour until the
/// 5-hour limit reaches 80 %, then turns orange, and red from 95 %.
enum Gauge {
    static func image(percent: Double?) -> NSImage {
        let level = Level(percent: percent ?? 0)
        let size = NSSize(width: 16, height: 16)
        let image = NSImage(size: size, flipped: false) { rect in
            let box = rect.insetBy(dx: 2.5, dy: 2.5)
            let center = NSPoint(x: rect.midX, y: rect.midY)
            let tint: NSColor = level == .critical ? .systemRed : level == .warn ? .systemOrange : .black

            let track = NSBezierPath(ovalIn: box)
            track.lineWidth = 2
            tint.withAlphaComponent(0.3).setStroke()
            track.stroke()

            let fraction = min(max((percent ?? 0) / 100, 0), 1)
            if fraction > 0 {
                let arc = NSBezierPath()
                arc.appendArc(withCenter: center, radius: box.width / 2, startAngle: 90,
                              endAngle: 90 - 360 * fraction, clockwise: true)
                arc.lineWidth = 2
                arc.lineCapStyle = .round
                tint.setStroke()
                arc.stroke()
            }
            return true
        }
        image.isTemplate = level == .normal
        return image
    }
}
