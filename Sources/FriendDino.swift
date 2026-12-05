import AppKit

/// Which paired friends get a dino on my screen: not hidden, in pairing order, at most `max`.
enum FriendDinos {
    static func shown(paired: [String], hidden: [String], max: Int, enabled: Bool) -> [String] {
        guard enabled else { return [] }
        return Array(paired.filter { !hidden.contains($0) }.prefix(Swift.max(0, max)))
    }
}

/// A paired friend's dino that lives on my desktop next to my own dino.
/// Online: wanders and plays near my dino (moves only — never uses my AI). Away: sleeps beside my dino (Zzz, faded).
/// Right-click: message / file / task / hide / disconnect. Leaves only when hidden or disconnected.
final class FriendDino {
    let id: String
    private(set) var name: String
    private var look: SharedLook
    private(set) var online = false
    private let window: NSWindow
    private let imageView = NSImageView()
    private let tag = NSTextField(labelWithString: "")
    private let bubble = NSTextField(wrappingLabelWithString: "")
    private let zzz = NSTextField(labelWithString: "Zzz")
    private var timer: Timer?
    private var t = Double.random(in: 0...3)
    private var x: CGFloat, y: CGFloat
    private var goal: CGFloat = 0, nextGoal = 0.0, hopUntil = 0.0, bubbleUntil = 0.0
    private var facingRight = true
    private var leaving: (() -> Void)?
    private let size: CGFloat = 60, w: CGFloat = 220, h: CGFloat = 60 + 22 + 62
    private let target: () -> NSRect
    var menu: ((FriendDino) -> NSMenu)?
    var onClick: ((FriendDino) -> Void)?
    var activity: () -> String = { "normal" }
    var onMoved: ((FriendDino) -> Void)?
    /// Put somewhere by the user (dragged): stays there.
    private(set) var pinned = false
    var spot: [Double] { [Double(x), Double(y)] }
    private var still: Bool { pinned || Store.shared.state.stayPut }

    init(id: String, name: String, look: SharedLook, online: Bool, spot: [Double]? = nil, target: @escaping () -> NSRect) {
        self.id = id; self.name = name; self.look = look; self.online = online; self.target = target
        let tr = target()
        let screen = NSScreen.screens.first { $0.frame.intersects(tr) } ?? NSScreen.main!
        let vf = screen.visibleFrame
        if let spot, spot.count == 2, NSScreen.screens.contains(where: { $0.frame.contains(NSPoint(x: spot[0] + 30, y: spot[1] + 10)) }) {
            x = CGFloat(spot[0]); y = CGFloat(spot[1]); pinned = true                  // where the user left it
        } else if Store.shared.state.stayPut {
            let right = tr.maxX + 10 + size <= vf.maxX                                  // appear right beside my dino
            x = right ? tr.maxX - 20 : tr.minX - size + 20
            x = min(max(x, vf.minX), vf.maxX - size)
            y = tr.minY
        } else {
            let fromLeft = tr.midX > vf.midX
            x = fromLeft ? vf.minX - size : vf.maxX     // walk in from the near edge
            y = tr.minY
        }
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: w, height: h), styleMask: .borderless, backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.level = .floating
        window.collectionBehavior = [.canJoinAllSpaces, .stationary]
        window.hasShadow = false
        let v = ClickView(frame: NSRect(x: 0, y: 0, width: w, height: h))
        v.owner = self
        imageView.frame = NSRect(x: (w - size) / 2, y: 0, width: size, height: size)
        imageView.imageScaling = .scaleProportionallyUpOrDown
        tag.frame = NSRect(x: 0, y: size + 2, width: w, height: 16)
        tag.alignment = .center
        tag.font = .systemFont(ofSize: 10, weight: .semibold)
        tag.textColor = .white
        tag.shadow = { let s = NSShadow(); s.shadowColor = .black; s.shadowBlurRadius = 2; s.shadowOffset = .zero; return s }()
        bubble.frame = NSRect(x: 6, y: size + 20, width: w - 12, height: 58)
        bubble.font = .systemFont(ofSize: 12, weight: .medium)
        bubble.textColor = .black
        bubble.drawsBackground = true
        bubble.backgroundColor = NSColor(white: 1, alpha: 0.95)
        bubble.wantsLayer = true
        bubble.layer?.cornerRadius = 8
        bubble.maximumNumberOfLines = 3
        bubble.alphaValue = 0
        zzz.font = .systemFont(ofSize: 13, weight: .bold)
        zzz.textColor = NSColor(white: 1, alpha: 0.9)
        zzz.frame = NSRect(x: w / 2 + 14, y: size - 12, width: 40, height: 18)
        v.addSubview(imageView); v.addSubview(tag); v.addSubview(zzz); v.addSubview(bubble)
        window.contentView = v
        refreshTag()
        place(hop: 0)
        window.orderFrontRegardless()
        timer = Timer.scheduledTimer(withTimeInterval: 1.0 / 30, repeats: true) { [weak self] _ in self?.tick() }
    }

    func update(name: String, look: SharedLook, online: Bool) {
        let woke = online && !self.online
        self.name = name; self.look = look; self.online = online
        refreshTag()
        if woke { say("다시 왔어! 🦖", seconds: 3); hopUntil = t + 1.5 }
    }

    func say(_ text: String, seconds: Double = 7) {
        bubble.stringValue = String(text.prefix(120))
        bubbleUntil = t + seconds
    }

    /// Walks off the screen (disconnected or hidden), then closes.
    func leave(saying text: String?, then done: @escaping () -> Void) {
        if let text { say(text, seconds: 3) }
        leaving = done
    }

    func close() {
        timer?.invalidate(); timer = nil
        window.orderOut(nil)
    }

    private func refreshTag() { tag.stringValue = online ? name : "\(name) · 자리 비움" }

    private func place(hop: CGFloat) { window.setFrameOrigin(NSPoint(x: x - (w - size) / 2, y: y + hop)) }

    private func tick() {
        let dt = 1.0 / 30
        t += dt
        let tr = target()
        let vf = (NSScreen.screens.first { $0.frame.intersects(tr) } ?? NSScreen.main!).visibleFrame
        var walking = false, hop: CGFloat = 0
        let (speed, wait): (CGFloat, ClosedRange<Double>) = switch activity() {
        case "calm": (40, 8...14)
        case "lively": (95, 3...6)
        default: (60, 5...9)
        }
        if let done = leaving {
            let dir: CGFloat = x + size / 2 < vf.midX ? -1 : 1
            x += dir * 80 * CGFloat(dt)
            facingRight = dir > 0
            walking = true
            if x < vf.minX - size - 10 || x > vf.maxX + 10 { leaving = nil; close(); done(); return }
        } else if still {                                       // stays put: only turns and hops in place
            facingRight = tr.midX > x + size / 2
            if t < hopUntil { hop = CGFloat(abs(sin(t * 7))) * 9 }
        } else if online {
            if t >= nextGoal {                                  // pick a new spot near my dino
                let side: CGFloat = Bool.random() ? -1 : 1
                goal = tr.midX + side * CGFloat.random(in: 70...220) - size / 2
                nextGoal = t + Double.random(in: wait)
                if Int.random(in: 0..<3) == 0 { hopUntil = t + 1.2 }
            }
            let g = min(max(goal, vf.minX), vf.maxX - size)
            if abs(g - x) > 2 {
                x += (g > x ? 1 : -1) * min(speed * CGFloat(dt), abs(g - x))
                facingRight = g > x
                walking = true
            } else { facingRight = tr.midX > x + size / 2 }
            if t < hopUntil { hop = CGFloat(abs(sin(t * 7))) * 9 }
        } else {                                                // away: nap right next to my dino
            let g = min(max(tr.minX - size - 4, vf.minX), vf.maxX - size)
            if abs(g - x) > 2 { x += (g > x ? 1 : -1) * min(50 * CGFloat(dt), abs(g - x)); facingRight = g > x; walking = true }
        }
        if !still && leaving == nil { y += (tr.minY - y) * 0.15 }   // floor or desktop rule: follow my dino's height
        let asleep = !online && !walking && leaving == nil
        window.alphaValue = asleep ? 0.6 : 1
        zzz.isHidden = !asleep
        if asleep { zzz.frame.origin.y = size - 12 + CGFloat(sin(t * 2)) * 3 }
        bubble.alphaValue = t < bubbleUntil ? 1 : 0
        imageView.image = look.image(size: size, walking: walking && Int(t * 6) % 2 == 0, flip: !facingRight)
        place(hop: hop)
    }

    private final class ClickView: NSView {
        weak var owner: FriendDino?
        private var start: NSPoint?, from = NSPoint.zero, dragged = false
        override func mouseDown(with e: NSEvent) {
            guard let o = owner, o.imageView.frame.contains(convert(e.locationInWindow, from: nil)) else { return }
            start = NSEvent.mouseLocation; from = NSPoint(x: o.x, y: o.y); dragged = false
        }
        override func mouseDragged(with e: NSEvent) {       // pick the friend dino up and move it, like mine
            guard let o = owner, let start else { return }
            let p = NSEvent.mouseLocation
            if hypot(p.x - start.x, p.y - start.y) > 3 { dragged = true }
            guard dragged else { return }
            o.x = from.x + p.x - start.x; o.y = from.y + p.y - start.y
            o.pinned = true
            o.place(hop: 0)
        }
        override func mouseUp(with e: NSEvent) {
            guard let o = owner, start != nil else { return }
            start = nil
            if dragged { o.onMoved?(o) } else { o.onClick?(o) }
        }
        override func rightMouseDown(with e: NSEvent) {
            guard let o = owner, let m = o.menu?(o) else { return }
            NSMenu.popUpContextMenu(m, with: e, for: self)
        }
    }
}
