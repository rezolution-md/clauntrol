import AppKit
import ClauntrolCore
import SwiftUI

struct ClauntrolApp: App {
    @StateObject private var model = AppModel()

    var body: some Scene {
        MenuBarExtra {
            PopoverView(model: model)
        } label: {
            // One image: the menu bar shows only one image and one text, and text only in its
            // own colour, so the orange count has to be drawn together with the rest.
            Image(nsImage: StatusImage.make(percent: model.usage?.headline?.percent,
                                            text: model.menuBaseTitle, needsYou: model.needsYouCount))
                .accessibilityLabel(model.menuTitle)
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

/// Claude's orange, for what is waiting on you.
let claudeOrange = NSColor(srgbRed: 0xD9 / 255.0, green: 0x77 / 255.0, blue: 0x57 / 255.0, alpha: 1)

/// The whole menu bar item: ring, "64% ▶2" in the menu bar's text colour, and the
/// waiting count in Claude's orange. It is drawn when shown, so the text colour follows
/// the menu bar's light or dark appearance.
enum StatusImage {
    static func make(percent: Double?, text: String, needsYou: Int) -> NSImage {
        let font = NSFont.menuBarFont(ofSize: 0)
        let base = NSAttributedString(string: text, attributes: [.font: font])
        let count = needsYou > 0 ? NSAttributedString(string: "?\(needsYou)", attributes: [
            .font: NSFont.systemFont(ofSize: font.pointSize, weight: .semibold)]) : nil
        let ring = NSSize(width: 16, height: 16)
        let gap: CGFloat = 4
        let height: CGFloat = 18
        var width = ring.width + gap + ceil(base.size().width)
        if let count { width += gap + ceil(count.size().width) }

        let image = NSImage(size: NSSize(width: width, height: height), flipped: false) { rect in
            let textColor = NSColor.labelColor
            Gauge.image(percent: percent, normalTint: textColor)
                .draw(in: NSRect(x: 0, y: (rect.height - ring.height) / 2, width: ring.width, height: ring.height))
            var x = ring.width + gap
            let baseColored = NSMutableAttributedString(attributedString: base)
            baseColored.addAttribute(.foregroundColor, value: textColor, range: NSRange(location: 0, length: base.length))
            baseColored.draw(at: NSPoint(x: x, y: (rect.height - base.size().height) / 2))
            x += ceil(base.size().width) + gap
            if let count {
                let orange = NSMutableAttributedString(attributedString: count)
                orange.addAttribute(.foregroundColor, value: claudeOrange, range: NSRange(location: 0, length: count.length))
                orange.draw(at: NSPoint(x: x, y: (rect.height - count.size().height) / 2))
            }
            return true
        }
        image.isTemplate = false
        return image
    }
}

/// The ring drawn in the menu bar. It follows the menu bar's own colour until the
/// 5-hour limit reaches 80 %, then turns orange, and red from 95 %.
enum Gauge {
    static func image(percent: Double?, normalTint: NSColor = .black) -> NSImage {
        let level = Level(percent: percent ?? 0)
        let size = NSSize(width: 16, height: 16)
        let image = NSImage(size: size, flipped: false) { rect in
            let box = rect.insetBy(dx: 2.5, dy: 2.5)
            let center = NSPoint(x: rect.midX, y: rect.midY)
            let tint: NSColor = level == .critical ? .systemRed : level == .warn ? .systemOrange : normalTint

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
