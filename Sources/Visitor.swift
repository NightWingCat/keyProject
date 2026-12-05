import AppKit

/// A paired friend's dino "visits": walks in from the nearest screen edge, says the message, waves and walks out.
/// Purely visual (no input); can be turned off in the menu.
final class Visitor {
    private static var current: Visitor?

    private let window: NSWindow
    private let imageView = NSImageView()
    private let bubble = NSTextField(wrappingLabelWithString: "")
    private var timer: Timer?
    private var t: Double = 0
    private let look: SharedLook
    private let startX: CGFloat, stopX: CGFloat, y: CGFloat
    private let size: CGFloat = 72

    static func show(_ look: SharedLook, name: String, text: String, near target: NSRect) {
        current?.finish()
        current = Visitor(look: look, name: name, text: text, near: target)
    }

    private init(look: SharedLook, name: String, text: String, near target: NSRect) {
        self.look = look
        let screen = NSScreen.screens.first { $0.frame.intersects(target) } ?? NSScreen.main!
        let vf = screen.visibleFrame
        let fromLeft = target.midX > vf.midX
        let w: CGFloat = 240, h: CGFloat = size + 70
        y = max(vf.minY, target.minY)
        startX = fromLeft ? vf.minX - w : vf.maxX
        stopX = fromLeft ? max(vf.minX, target.minX - w + 20) : min(vf.maxX - w, target.maxX - 20)
        window = NSWindow(contentRect: NSRect(x: startX, y: y, width: w, height: h), styleMask: .borderless, backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.level = .floating
        window.ignoresMouseEvents = true
        window.collectionBehavior = [.canJoinAllSpaces, .stationary]
        window.hasShadow = false
        let v = NSView(frame: NSRect(x: 0, y: 0, width: w, height: h))
        imageView.frame = NSRect(x: (w - size) / 2, y: 0, width: size, height: size)
        imageView.imageScaling = .scaleProportionallyUpOrDown
        bubble.frame = NSRect(x: 8, y: size + 4, width: w - 16, height: 60)
        bubble.stringValue = "\(name)님 디노: \(text.prefix(80))"
        bubble.font = .systemFont(ofSize: 12, weight: .medium)
        bubble.textColor = .black
        bubble.drawsBackground = true
        bubble.backgroundColor = NSColor(white: 1, alpha: 0.95)
        bubble.wantsLayer = true
        bubble.layer?.cornerRadius = 8
        bubble.maximumNumberOfLines = 3
        bubble.alphaValue = 0
        v.addSubview(imageView); v.addSubview(bubble)
        window.contentView = v
        window.orderFrontRegardless()
        render(walking: true, facingRight: fromLeft)
        timer = Timer.scheduledTimer(withTimeInterval: 1.0 / 30, repeats: true) { [weak self] _ in self?.tick() }
    }

    private func render(walking: Bool, facingRight: Bool) {
        imageView.image = look.image(size: size, walking: walking, flip: !facingRight)
    }

    private func tick() {
        t += 1.0 / 30
        let walkIn = 2.0, stay = 5.0, walkOut = 2.0
        var x: CGFloat
        let right = startX < stopX
        if t < walkIn {
            x = startX + (stopX - startX) * CGFloat(t / walkIn)
            render(walking: Int(t * 6) % 2 == 0, facingRight: right)
        } else if t < walkIn + stay {
            x = stopX
            bubble.alphaValue = 1
            render(walking: false, facingRight: right)
        } else if t < walkIn + stay + walkOut {
            bubble.alphaValue = 0
            let k = CGFloat((t - walkIn - stay) / walkOut)
            x = stopX + (startX - stopX) * k
            render(walking: Int(t * 6) % 2 == 0, facingRight: !right)
        } else { finish(); return }
        let hop: CGFloat = t < walkIn + stay && t > walkIn ? CGFloat(abs(sin((t - walkIn) * 3))) * 6 : 0
        window.setFrameOrigin(NSPoint(x: x, y: y + hop))
    }

    private func finish() {
        timer?.invalidate(); timer = nil
        window.orderOut(nil)
        if Visitor.current === self { Visitor.current = nil }
    }
}
