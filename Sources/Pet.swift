import AppKit

// Canvas in sprite units: the 24x24 sprite sits at (4, 6), leaving room above for emotes.
let canvasW = 32
let canvasH = 30
let spriteX = 4.0
let spriteY = 6.0

enum Mode { case egg, hatching, idle, walk, sleep, drag, air, eat, climb, spin, look }
enum Emote { case none, think, bang, heart, sleep }

// MARK: - Windows

final class PetWindow: NSPanel {
    init() {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        level = .floating
        collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        isMovable = false
        hidesOnDeactivate = false
    }
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

final class PetView: NSView {
    weak var pet: PetController?
    private var downScreen: NSPoint = .zero
    private var downOrigin: NSPoint = .zero
    private var dragging = false

    private var strokeDistance: CGFloat = 0
    private var lastMove: NSPoint?

    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                       owner: self, userInfo: nil))
    }

    // Moving the mouse back and forth over the dinosaur = petting.
    override func mouseMoved(with event: NSEvent) {
        let p = NSEvent.mouseLocation
        if let last = lastMove { strokeDistance += hypot(p.x - last.x, p.y - last.y) }
        lastMove = p
        if strokeDistance > 260 { strokeDistance = 0; pet?.petted() }
    }
    override func mouseExited(with event: NSEvent) { lastMove = nil; strokeDistance = 0 }

    override func draw(_ dirtyRect: NSRect) {
        guard let pet, let ctx = NSGraphicsContext.current?.cgContext else { return }
        drawLayers(pet.layers(), scale: CGFloat(pet.scale), in: ctx, canvasHeight: canvasH, flippedCoords: true)
    }

    override func mouseDown(with event: NSEvent) {
        downScreen = NSEvent.mouseLocation
        downOrigin = window?.frame.origin ?? .zero
        dragging = false
    }

    override func mouseDragged(with event: NSEvent) {
        let p = NSEvent.mouseLocation
        let dx = p.x - downScreen.x, dy = p.y - downScreen.y
        if !dragging && hypot(dx, dy) > 4 { dragging = true; pet?.beginDrag() }
        if dragging { pet?.dragTo(NSPoint(x: downOrigin.x + dx, y: downOrigin.y + dy)) }
    }

    override func mouseUp(with event: NSEvent) {
        if dragging { pet?.endDrag() } else { pet?.clicked() }
        dragging = false
    }

    override func rightMouseDown(with event: NSEvent) {
        guard let menu = pet?.contextMenu() else { return }
        NSMenu.popUpContextMenu(menu, with: event, for: self)
    }
}

/// Small speech bubble that floats above the pet.
final class BubbleWindow: NSPanel {
    private let label = NSTextField(wrappingLabelWithString: "")
    private let box = NSView()
    private var hideTimer: Timer?

    init() {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 200, height: 40), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .floating
        collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        ignoresMouseEvents = true
        box.wantsLayer = true
        box.layer?.backgroundColor = NSColor(white: 1, alpha: 0.97).cgColor
        box.layer?.cornerRadius = 10
        box.layer?.borderColor = hexColor(0x1B3A1F).cgColor
        box.layer?.borderWidth = 2
        label.font = .systemFont(ofSize: 13, weight: .medium)
        label.textColor = hexColor(0x1B2B1B)
        label.maximumNumberOfLines = 6
        box.addSubview(label)
        contentView = box
    }

    func show(_ text: String, above anchor: NSRect, duration: TimeInterval = 4) {
        label.stringValue = text
        let maxW: CGFloat = 230
        let size = label.sizeThatFits(NSSize(width: maxW, height: 400))
        let w = min(maxW, ceil(size.width)) + 20, h = ceil(size.height) + 14
        label.frame = NSRect(x: 10, y: 7, width: w - 20, height: h - 14)
        setContentSize(NSSize(width: w, height: h))
        follow(anchor)
        orderFrontRegardless()
        hideTimer?.invalidate()
        hideTimer = Timer.scheduledTimer(withTimeInterval: duration, repeats: false) { [weak self] _ in self?.orderOut(nil) }
    }

    func follow(_ anchor: NSRect) {
        guard isVisible || frame.width > 0 else { return }
        var x = anchor.midX - frame.width / 2
        if let screen = NSScreen.screens.first(where: { $0.frame.intersects(anchor) }) ?? NSScreen.main {
            x = max(screen.visibleFrame.minX + 4, min(x, screen.visibleFrame.maxX - frame.width - 4))
        }
        setFrameOrigin(NSPoint(x: x, y: anchor.maxY - 4))
    }
}

// MARK: - Controller

final class PetController: NSObject {
    let window = PetWindow()
    let view = PetView()
    let bubble = BubbleWindow()

    var onClick: (() -> Void)?
    var onPetted: (() -> Void)?
    var onAte: (() -> Void)?
    var onHatched: (() -> Void)?
    var menuProvider: (() -> NSMenu)?
    var onMoved: (() -> Void)?

    var scale: Int { Store.shared.state.scale }
    private(set) var mode: Mode = .idle
    var emote: Emote = .none
    var talkingUntil: Date = .distantPast
    var stayStill = false          // (unused now: the pet keeps playing while the chat is open)
    /// While the chat is open the pet plays within ~300 pt of this point (window origin).
    var leash: NSPoint?

    private var pos = NSPoint.zero  // window origin
    private var vx: CGFloat = 0, vy: CGFloat = 0
    private var facingRight = true
    private var modeTime: TimeInterval = 0
    private var idleFor: TimeInterval = 3
    private var walkTarget: CGFloat = 0
    private var platforms: [Platform] = []
    private var standing: Platform?        // the surface the dino is on (nil while airborne)
    private var lastScan: TimeInterval = -1
    private var climbAfterWalk = false
    private var walkTargetY: CGFloat = 0
    private var speedMul: CGFloat = 1      // 1 = walk, ~2.6 = run
    private var hopsLeft = 0               // bouncy hop series
    private var chasing = false
    private var chaseUntil: TimeInterval = 0
    private var restY: CGFloat?            // desktop rule: the height the dino stands at
    private var climbRight = true
    private var climbTop: CGFloat = 0
    private var lastInteraction = Date()
    private var clock: TimeInterval = 0
    private var timer: Timer?

    private var celebrateUntil: TimeInterval = 0
    private var lastPet: TimeInterval = -10
    private var eatStartedFull = false

    // egg
    private var crack = 0
    private var eggTimer: TimeInterval = 0
    private var wobbleUntil: TimeInterval = 0

    override init() {
        super.init()
        view.pet = self
        window.contentView = view
        resize()
        let vf = currentScreen().visibleFrame
        pos = NSPoint(x: vf.midX - window.frame.width / 2, y: groundY())
        window.setFrameOrigin(pos)
        mode = Store.shared.state.hatched ? .idle : .egg
    }

    func start() {
        window.orderFrontRegardless()
        timer = Timer(timeInterval: 1.0 / 30, repeats: true) { [weak self] _ in self?.tick(1.0 / 30) }
        RunLoop.main.add(timer!, forMode: .common)
        if mode == .egg {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [weak self] in
                self?.say("톡… 톡… 알이 움직여요. 살살 눌러 보세요!", duration: 6)
            }
        }
    }

    func resize() {
        let s = CGFloat(scale)
        let size = NSSize(width: CGFloat(canvasW) * s, height: CGFloat(canvasH) * s)
        window.setContentSize(size)
        view.frame = NSRect(origin: .zero, size: size)
        if mode != .drag && mode != .air && mode != .climb { pos.y = restingY() }
        window.setFrameOrigin(pos)
        view.needsDisplay = true
    }

    var frame: NSRect { window.frame }
    var spriteRect: NSRect {
        let s = CGFloat(scale)
        return NSRect(x: pos.x + CGFloat(spriteX) * s, y: pos.y, width: 24 * s, height: 24 * s)
    }

    private func currentScreen() -> NSScreen {
        let center = NSPoint(x: window.frame.midX, y: window.frame.midY)
        return NSScreen.screens.first(where: { $0.frame.contains(center) }) ?? NSScreen.main ?? NSScreen.screens[0]
    }

    private func groundY() -> CGFloat { currentScreen().visibleFrame.minY - CGFloat(scale) }

    /// Window origin y while standing on `p`.
    private func standY(_ p: Platform?) -> CGFloat { (p?.y ?? currentScreen().visibleFrame.minY) - CGFloat(scale) }
    /// "floor": floor + window tops. "desktop": roam the whole desktop in 2D, staying where it is put.
    var desktop: Bool { Store.shared.state.moveRule == "desktop" }
    private func standRange() -> ClosedRange<CGFloat> {
        let vf = currentScreen().visibleFrame
        let top = vf.maxY - CGFloat(canvasH) * CGFloat(scale) + CGFloat(spriteY) * CGFloat(scale)
        return groundY()...max(groundY(), top)
    }
    /// Window origin y when not jumping: the surface below, or (desktop rule) wherever it was put down.
    private func restingY() -> CGFloat {
        guard desktop, let r = restY else { return standY(standing) }
        let range = standRange()
        return min(max(r, range.lowerBound), range.upperBound)
    }
    func moveRuleChanged() {
        restY = pos.y
        if mode == .walk { setMode(.idle) }
        if !desktop && (mode == .idle || mode == .sleep) { standing = nil; vx = 0; vy = 0; setMode(.air) }   // drop down
    }
    private var feetX: CGFloat { pos.x + CGFloat(spriteX + 12) * CGFloat(scale) }
    private func floorPlatform() -> Platform {
        let vf = currentScreen().visibleFrame
        return Platform(win: -1, minX: vf.minX, maxX: vf.maxX, y: vf.minY, winX: vf.minX)
    }

    /// Re-reads the screen floors and the tops of other apps' windows, and keeps the dino riding
    /// the window it stands on (or falling when that window moves away or closes).
    private func rescan() {
        platforms = Platforms.scan(dinoHeight: 26 * CGFloat(scale))
        guard !desktop, let cur = standing, mode != .air, mode != .drag, mode != .climb else { return }
        if cur.win == -1 { standing = platforms.first(where: { $0.win == -1 && $0.contains(feetX) }) ?? floorPlatform(); return }
        let dx = (platforms.first(where: { $0.win == cur.win })?.winX ?? cur.winX) - cur.winX
        let fx = feetX + dx
        if let p = platforms.filter({ $0.win == cur.win && $0.contains(fx) }).min(by: { abs($0.y - cur.y) < abs($1.y - cur.y) }) {
            pos.x += dx
            standing = p
        } else {
            standing = nil          // the window went away: fall
            vy = 0; vx = 0
            if mode != .hatching && mode != .egg { setMode(.air) }
        }
    }

    /// Ballistic hop onto another surface.
    private func hop(to p: Platform) {
        let s = CGFloat(scale)
        // land somewhere near, not across the whole screen
        let lo = max(p.minX + 12 * s, feetX - 110 * s), hi = min(p.maxX - 12 * s, feetX + 110 * s)
        guard p.maxX - p.minX > 24 * s else { return }
        let targetFeet = hi > lo ? CGFloat.random(in: lo...hi) : min(max(feetX, p.minX + 12 * s), p.maxX - 12 * s)
        let dx = targetFeet - feetX
        let dy = standY(p) - pos.y
        let g = 900 * s / 4
        var t = min(1.4, max(0.7, 0.6 + abs(dx) / (220 * s)))
        if dy > 0 { t = max(t, (2 * dy / g).squareRoot() * 1.35) }
        vx = dx / t
        vy = (dy + 0.5 * g * t * t) / t
        facingRight = dx >= 0
        standing = nil
        setMode(.air)
        Sound.play("Bottle")
    }

    // MARK: Speech

    func say(_ text: String, duration: TimeInterval = 4, speak: Bool = true) {
        bubble.show(text, above: spriteRect, duration: duration)
        if speak { Speaker.speak(text) }
    }

    func celebrate() { celebrateUntil = clock + 1.6; Sound.play("Glass") }

    func petted() {
        guard [.idle, .walk, .sleep, .look, .spin].contains(mode), clock - lastPet > 3 else { return }
        lastPet = clock
        lastInteraction = Date()
        if mode != .idle { chasing = false; speedMul = 1; setMode(.idle) }
        emote = .heart
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.8) { [weak self] in
            if self?.emote == .heart { self?.emote = .none }
        }
        Sound.play("Purr")
        onPetted?()
    }

    /// Drops an apple from above; the dinosaur munches it.
    func feed() {
        guard mode != .egg && mode != .hatching && mode != .eat else { return }
        lastInteraction = Date()
        facingRight = true
        if standing == nil { standing = floorPlatform() }
        pos.y = restingY()
        setMode(.eat)
    }

    // MARK: Interaction

    func clicked() {
        lastInteraction = Date()
        switch mode {
        case .egg:
            crack += 1
            eggTimer = 0
            wobbleUntil = clock + 0.5
            Sound.play("Pop")
            if crack >= 4 { setMode(.hatching); Sound.play("Hero") }
        case .hatching, .eat: break
        case .sleep:
            setMode(.idle)
            say("하암… 깼어!", duration: 2)
            onClick?()
        default:
            if mode != .air { jump(160) }
            onClick?()
        }
    }

    func beginDrag() {
        guard mode != .hatching && mode != .egg else { return }   // dragging the egg must not skip hatching
        lastInteraction = Date()
        setMode(.drag)
    }

    func dragTo(_ p: NSPoint) {
        guard mode == .drag else { return }
        pos = p
        window.setFrameOrigin(pos)
        onMoved?()
    }

    func endDrag() {
        guard mode == .drag else { return }
        vy = 0; vx = 0
        standing = nil
        restY = pos.y
        setMode(desktop ? .idle : .air)          // desktop rule: stays where it was put
    }

    func jump(_ v: CGFloat) {
        if mode != .air { restY = pos.y }    // desktop rule: land back where it jumped from
        hopsLeft = 0
        vy = v * CGFloat(scale) / 4; vx = 0; standing = nil; setMode(.air)
    }

    func wake() { if mode == .sleep { setMode(.idle) }; lastInteraction = Date() }

    func forceSleep() {
        guard [.idle, .walk, .look, .spin].contains(mode) else { return }
        chasing = false; speedMul = 1
        setMode(.sleep)
    }

    func contextMenu() -> NSMenu? { menuProvider?() }

    func resetToEgg() {
        crack = 0
        eggTimer = 0
        setMode(.egg)
        standing = floorPlatform()
        pos.y = groundY()
        window.setFrameOrigin(pos)
        say("다시 알이 됐어요… 톡톡 두드려 주세요.", duration: 5)
    }

    func comeHere() {
        let vf = NSScreen.main?.visibleFrame ?? currentScreen().visibleFrame
        pos = NSPoint(x: vf.midX - window.frame.width / 2, y: vf.midY)
        window.setFrameOrigin(pos)
        window.orderFrontRegardless()
        vy = 0; vx = 0
        standing = nil
        restY = pos.y
        if mode != .egg && mode != .hatching { setMode(.air) }
    }

    private func setMode(_ m: Mode) {
        mode = m
        modeTime = 0
        if m == .idle {
            switch PetController.activity {
            case 0: idleFor = Double.random(in: 3...7)
            case 2: idleFor = Double.random(in: 0.4...1.4)
            default: idleFor = Double.random(in: 1...3)
            }
        }
    }

    // MARK: Simulation

    private func tick(_ dt: TimeInterval) {
        clock += dt
        modeTime += dt
        let s = CGFloat(scale)
        let vf = currentScreen().visibleFrame
        if standing == nil && mode != .air && mode != .drag && mode != .climb { standing = floorPlatform() }
        if clock - lastScan > 0.5 { lastScan = clock; rescan() }

        switch mode {
        case .egg:
            eggTimer += dt
            if eggTimer > 12 { eggTimer = 0; crack += 1; wobbleUntil = clock + 0.6; if crack >= 4 { setMode(.hatching); Sound.play("Hero") } }
            if Int(clock * 10) % 40 == 0 && wobbleUntil < clock { wobbleUntil = clock + 0.45 }
        case .hatching:
            if modeTime > 3.6 {
                Store.shared.state.hatched = true
                Store.shared.state.bornAt = Date()
                setMode(.idle)
                jump(200)
                say("안녕! 나는 \(Store.shared.state.name)야 🦖\n나를 눌러서 말 걸어 줘!", duration: 8)
                onHatched?()
            }
        case .eat:
            if modeTime > 2.8 {
                setMode(.idle)
                onAte?()
            }
        case .idle:
            if Date() < talkingUntil { modeTime = 0; break }          // pause only while talking
            if Date().timeIntervalSince(lastInteraction) > 600 && emote == .none { setMode(.sleep); break }
            if modeTime > idleFor { chooseActivity(vf: vf, s: s) }
        case .walk:
            if Date() < talkingUntil { chasing = false; setMode(.idle); break }
            if chasing {
                let c = NSEvent.mouseLocation
                walkTarget = max(vf.minX - CGFloat(spriteX) * s, min(c.x - CGFloat(spriteX + 12) * s, vf.maxX - window.frame.width + CGFloat(spriteX) * s))
                if desktop { let r = standRange(); walkTargetY = min(max(c.y - 4 * s, r.lowerBound), r.upperBound) }
            }
            let step = 14 * s * speedMul * CGFloat(dt)
            let dx = walkTarget - pos.x, dy = desktop ? walkTargetY - pos.y : 0
            let dist = hypot(dx, dy)
            if dist <= step || (chasing && clock > chaseUntil) {
                if dist <= step { pos.x = walkTarget; if desktop { pos.y = walkTargetY } }
                if desktop { restY = pos.y }
                let ran = speedMul > 1, chased = chasing
                speedMul = 1; chasing = false
                if chased && dist <= step {
                    emote = .heart
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { [weak self] in if self?.emote == .heart { self?.emote = .none } }
                }
                if ran && Bool.random() { startHops(1) } else { setMode(.idle) }   // skid to a stop with a little hop
            } else {
                pos.x += dx / dist * step
                if desktop { pos.y += dy / dist * step; restY = pos.y }
                if abs(dx) > 0.5 { facingRight = dx > 0 }
            }
        case .spin:
            if Int(modeTime / 0.15) != Int((modeTime - dt) / 0.15) { facingRight.toggle() }
            if modeTime > 1.2 { setMode(.idle) }
        case .look:
            if Int(modeTime / 1.1) != Int((modeTime - dt) / 1.1) { facingRight.toggle() }
            if modeTime > 3.3 || Date() < talkingUntil { setMode(.idle) }
        case .climb:
            if stayStill { break }
            if pos.y < climbTop {
                pos.y = min(climbTop, pos.y + 10 * s * CGFloat(dt))
                modeTime = 0
            } else if modeTime > 2.2 {      // look around, then leap off the wall
                vx = (climbRight ? -1 : 1) * 110 * s / 4
                vy = 140 * s / 4
                facingRight = !climbRight
                setMode(.air)
                Sound.play("Bottle")
            }
        case .sleep:
            if emote != .none && emote != .sleep { setMode(.idle) }
        case .drag:
            break
        case .air:
            let oldY = pos.y
            vy -= 900 * s / 4 * CGFloat(dt)
            pos.y += vy * CGFloat(dt)
            pos.x += vx * CGFloat(dt)
            if vx != 0 { facingRight = vx > 0 }
            let minAir = vf.minX - CGFloat(spriteX) * s, maxAir = vf.maxX - window.frame.width + CGFloat(spriteX) * s
            if (pos.x <= minAir && vx < 0) || (pos.x >= maxAir && vx > 0) { vx = -vx * 0.8 }   // bounce off the screen edge
            if vy <= 0 && desktop {
                let rest = restingY()
                if pos.y <= rest {
                    pos.y = rest
                    if hopsLeft > 0 { hopsLeft -= 1; vy = 120 * s / 4; break }   // boing, boing
                    vx = 0
                    if vy < -260 * s / 4 { vy = -vy * 0.3 } else { vy = 0; setMode(.idle) }
                }
            } else if vy <= 0 {
                let fx = feetX
                let surfaces = platforms.isEmpty ? [floorPlatform()] : platforms
                if let land = surfaces.filter({ $0.contains(fx) && standY($0) <= oldY + 0.5 && standY($0) >= pos.y })
                                      .max(by: { $0.y < $1.y }) {
                    pos.y = standY(land)
                    standing = land
                    if hopsLeft > 0 { hopsLeft -= 1; vy = 120 * s / 4; standing = nil; break }   // boing, boing
                    vx = 0
                    if vy < -260 * s / 4 && land.win == -1 { vy = -vy * 0.3; standing = nil } else { vy = 0; setMode(.idle) }
                } else if pos.y < groundY() - 400 * s / 4 {   // fell past every surface (screen gap)
                    pos.y = groundY(); standing = floorPlatform(); vy = 0; vx = 0; setMode(.idle)
                }
            }
        }

        // keep on screen
        let minX = vf.minX - CGFloat(spriteX) * s
        let maxX = vf.maxX - window.frame.width + CGFloat(spriteX) * s
        if mode != .drag { pos.x = max(minX, min(pos.x, maxX)) }
        if mode != .drag && mode != .air && mode != .climb { pos.y = restingY() }

        if Platforms.trace, Int(clock * 30) % 30 == 0 {
            print(String(format: "trace t=%.0f mode=%@ x=%.0f y=%.0f on=%d plats=%d", clock, "\(mode)", pos.x, pos.y, standing?.win ?? -2, platforms.count))
            fflush(stdout)
        }
        if window.frame.origin != pos { window.setFrameOrigin(pos); onMoved?() }
        if bubble.isVisible { bubble.follow(spriteRect) }
        view.needsDisplay = true
    }

    // MARK: Play

    /// "calm" | "normal" | "lively": how long the pet rests and how often it runs and jumps.
    static var activity: Int {
        switch Store.shared.state.activity { case "calm": return 0; case "lively": return 2; default: return 1 }
    }

    private func chooseActivity(vf: NSRect, s: CGFloat) {
        if Store.shared.state.stayPut {           // stays put: only looks around where it is
            if Double.random(in: 0...1) < 0.25 { setMode(.look) } else {
                if Double.random(in: 0...1) < 0.3 { facingRight.toggle() }
                setMode(.idle)
            }
            return
        }
        //                walk run hop big spin look chase rest window-hop
        let table: [[Int]] = [[30, 3, 4, 2, 3, 25, 2, 31, 6],    // calm
                              [30, 15, 12, 8, 8, 12, 6, 9, 12],  // normal
                              [24, 22, 16, 12, 10, 6, 9, 1, 14]] // lively
        let w = table[PetController.activity]
        var roll = Int.random(in: 0..<w.reduce(0, +)), pick = 0
        while roll >= w[pick] { roll -= w[pick]; pick += 1 }
        switch pick {
        case 0: walkSomewhere(vf: vf, s: s, far: false, run: false)
        case 1: walkSomewhere(vf: vf, s: s, far: true, run: true)
        case 2: facingRight = Bool.random(); startHops(Int.random(in: 2...4))
        case 3:
            restY = pos.y; standing = nil
            vy = 270 * s / 4; vx = (facingRight ? 1 : -1) * CGFloat.random(in: 40...90) * s / 4
            setMode(.air); Sound.play("Bottle")
        case 4: setMode(.spin)
        case 5: setMode(.look)
        case 6: chasing = true; chaseUntil = clock + 5; speedMul = 1.6; setMode(.walk)
        case 8 where !desktop && Store.shared.state.roam && leash == nil:
            if let p = hopCandidate() { hop(to: p) } else { walkSomewhere(vf: vf, s: s, far: false, run: false) }
        default:
            if Double.random(in: 0...1) < 0.3 { facingRight.toggle() }
            setMode(.idle)
        }
    }

    private func walkSomewhere(vf: NSRect, s: CGFloat, far: Bool, run: Bool) {
        let w = window.frame.width
        var minX = vf.minX - CGFloat(spriteX) * s, maxX = vf.maxX - w + CGFloat(spriteX) * s
        if !desktop {   // on the floor or a window top: stay on that surface
            let plat = standing ?? floorPlatform()
            let half = CGFloat(spriteX + 12) * s
            minX = max(minX, plat.minX + 8 * s - half); maxX = min(maxX, plat.maxX - 8 * s - half)
        }
        let range = standRange()
        var minY = range.lowerBound, maxY = range.upperBound
        if let c = leash {          // chat open: play near it
            minX = max(minX, c.x - 300); maxX = min(maxX, c.x + 300)
            minY = max(minY, c.y - 300); maxY = min(maxY, c.y + 300)
        }
        if minX > maxX { swap(&minX, &maxX) }
        if minY > maxY { swap(&minY, &maxY) }
        walkTarget = CGFloat.random(in: minX...maxX)
        if far && abs(walkTarget - pos.x) < (maxX - minX) / 3 {   // runs go somewhere far
            walkTarget = pos.x - minX > maxX - pos.x ? minX + CGFloat.random(in: 0...1) * (maxX - minX) / 4
                                                     : maxX - CGFloat.random(in: 0...1) * (maxX - minX) / 4
        }
        walkTargetY = desktop ? CGFloat.random(in: minY...maxY) : pos.y
        speedMul = run ? 2.6 : 1
        facingRight = walkTarget > pos.x
        setMode(.walk)
    }

    private func startHops(_ n: Int) {
        restY = pos.y
        hopsLeft = max(0, n - 1)
        standing = nil
        vy = 120 * CGFloat(scale) / 4
        vx = (facingRight ? 1 : -1) * 35 * CGFloat(scale) / 4
        setMode(.air)
    }

    private func hopCandidate() -> Platform? {
        let s = CGFloat(scale)
        let here = standing
        let list = platforms.filter { p in
            if let h = here, h.win == p.win, abs(h.y - p.y) < 1 { return false }
            let dy = standY(p) - pos.y
            let mid = (p.minX + p.maxX) / 2
            return dy < 110 * s && abs(mid - feetX) < 260 * s && p.maxX - p.minX > 30 * s
        }
        // being up on a window: sometimes just go back down to the floor
        if let h = here, h.win != -1, Double.random(in: 0...1) < 0.35 {
            return platforms.first(where: { $0.win == -1 && $0.contains(feetX) })
        }
        return list.randomElement()
    }

    // MARK: Rendering

    func layers() -> [Layer] {
        var out: [Layer] = []
        let t = clock
        switch mode {
        case .egg:
            let wob = clock < wobbleUntil ? (Int(t * 14) % 2 == 0 ? -1.0 : 1.0) : 0
            out.append(Layer(grid: Sprites.crackedEgg(crack), x: spriteX + wob, y: spriteY))
        case .hatching:
            let m = modeTime
            if m < 1.0 {
                let wob = Int(t * 22) % 2 == 0 ? -1.0 : 1.0
                out.append(Layer(grid: Sprites.crackedEgg(3), x: spriteX + wob, y: spriteY))
            } else if m < 1.25 {
                out.append(Layer(grid: Sprites.crackedEgg(3), x: spriteX, y: spriteY))
                out += sparkles(phase: m - 1.0)
            } else if m < 2.9 {
                let k = (m - 1.25) / 1.65
                out.append(Layer(grid: Int(m * 3) % 4 == 0 ? Look.blink : Look.base, x: spriteX, y: spriteY + 3))
                out.append(Layer(grid: Sprites.eggBottom, x: spriteX, y: spriteY))
                out.append(Layer(grid: Sprites.eggTop, x: spriteX - k * 9, y: spriteY - k * 14, alpha: CGFloat(max(0, 1 - k * 1.1))))
                if m < 1.6 { out += sparkles(phase: m - 1.0) }
            } else {
                let k = min(1, (m - 2.9) / 0.6)
                out.append(Layer(grid: Look.happy, x: spriteX, y: spriteY + 3 * (1 - k)))
                out.append(Layer(grid: Sprites.eggBottomLeft, x: spriteX - k * 6, y: spriteY + k * 2, alpha: CGFloat(1 - k)))
                out.append(Layer(grid: Sprites.eggBottomRight, x: spriteX + k * 6, y: spriteY + k * 2, alpha: CGFloat(1 - k)))
            }
            return out
        case .eat:
            let m = modeTime
            let mouthX = spriteX + 19, mouthY = spriteY + 6
            if m < 0.7 {
                let k = m / 0.7
                out.append(Layer(grid: Look.dressed(Look.talk, stage: Companion.stage.level), x: spriteX, y: spriteY))
                out.append(Layer(grid: Sprites.apple, x: mouthX, y: -9 + (mouthY + 9) * k))
            } else {
                let chew = Int(m * 6) % 2 == 0
                let base = chew ? Look.talk : Look.happy
                out.append(Layer(grid: Look.dressed(base, stage: Companion.stage.level), x: spriteX, y: spriteY + (chew ? 0 : 1)))
                let eaten = min(1, (m - 0.7) / 1.6)
                let rows = Int(Double(Sprites.apple.h) * eaten)
                let left = Sprites.apple.filtered { x, _ in x >= rows }
                if eaten < 1 { out.append(Layer(grid: left, x: mouthX, y: mouthY)) }
                if m > 2.3 { out.append(Layer(grid: Sprites.heart, x: spriteX + 18, y: 0 - (m - 2.3) * 4)) }
            }
            return out
        case .climb:
            let moving = pos.y < climbTop
            let base = moving && Int(t * 6) % 2 == 0 ? Look.walk : (moving ? Look.base : Look.happy)
            let g = Look.dressed(base, stage: Companion.stage.level).rotatedCCW()
            out.append(Layer(grid: g, x: spriteX, y: spriteY, flip: !climbRight))
        default:
            out.append(Layer(grid: Look.dressed(dinoFrame(), stage: Companion.stage.level),
                             x: spriteX, y: spriteY + bob(), flip: !facingRight))
        }
        out += emoteLayers()
        if clock < celebrateUntil { out += sparkles(phase: 1.0 - (celebrateUntil - clock) / 1.6 * 0.8) }
        return out
    }

    private func dinoFrame() -> Grid {
        let t = clock
        switch mode {
        case .sleep: return Look.sleep
        case .walk: return Int(t * 6) % 2 == 0 ? Look.walk : Look.base
        case .air, .drag, .spin: return Look.happy
        case .look: return t.truncatingRemainder(dividingBy: 1.1) < 0.12 ? Look.blink : Look.base
        default:
            if Date() < talkingUntil { return Int(t * 6) % 2 == 0 ? Look.talk : Look.base }
            if emote == .heart { return Look.happy }
            let blink = t.truncatingRemainder(dividingBy: 3.7) < 0.15
            return blink ? Look.blink : Look.base
        }
    }

    private func bob() -> Double {
        switch mode {
        case .idle: return Int(clock * 2) % 2 == 0 ? 0 : 1
        case .walk: return Int(clock * 6) % 2 == 0 ? 0 : -1
        case .sleep: return Int(clock * 1.2) % 2 == 0 ? 0 : 1
        case .look: return 1
        case .spin: return Int(clock * 8) % 2 == 0 ? 0 : -1
        default: return 0
        }
    }

    private func emoteLayers() -> [Layer] {
        let ex = facingRight ? 24.0 : 2.0
        let e: Emote = mode == .sleep ? .sleep : emote
        switch e {
        case .none: return []
        case .sleep:
            let p = clock.truncatingRemainder(dividingBy: 2.0) / 2.0
            return [Layer(grid: Sprites.z, x: ex, y: 5 - p * 4, alpha: CGFloat(1 - p * 0.6)),
                    Layer(grid: Sprites.zSmall, x: ex - (facingRight ? 3 : -4), y: 8 - p * 2, alpha: 0.8)]
        case .think:
            let n = Int(clock * 3) % 4
            return (0..<n).map { i in Layer(grid: Sprites.dot, x: ex - 4 + Double(i) * 4, y: 2) }
        case .bang:
            return [Layer(grid: Sprites.bang, x: ex + 1, y: Int(clock * 4) % 2 == 0 ? 0 : 1)]
        case .heart:
            return [Layer(grid: Sprites.heart, x: ex - 1, y: 1 - (clock.truncatingRemainder(dividingBy: 1)) * 2)]
        }
    }

    private func sparkles(phase: Double) -> [Layer] {
        let r = 4 + phase * 30
        let pts: [(Double, Double)] = [(-1, -0.6), (1, -0.8), (-1.1, 0.5), (1.1, 0.4), (0, -1.2)]
        return pts.map { p in
            Layer(grid: Sprites.sparkle, x: spriteX + 10 + p.0 * r, y: spriteY + 10 + p.1 * r, alpha: CGFloat(max(0, 1 - phase * 1.2)))
        }
    }
}

enum Sound {
    static func play(_ name: String) {
        guard Store.shared.state.sound else { return }
        NSSound(named: NSSound.Name(name))?.play()
    }
}

/// A surface the dinosaur can stand on: a screen floor (win -1) or the uncovered top edge of a window.
struct Platform {
    var win: Int
    var minX: CGFloat, maxX: CGFloat, y: CGFloat
    var winX: CGFloat            // the window's left edge, to ride along when it moves
    func contains(_ x: CGFloat) -> Bool { x >= minX && x <= maxX }
}

enum Platforms {
    static let trace = ProcessInfo.processInfo.environment["DINOPET_TRACE"] != nil
    /// Reads window bounds (no Screen Recording permission needed for bounds).
    static func scan(dinoHeight: CGFloat) -> [Platform] {
        var out: [Platform] = NSScreen.screens.map {
            Platform(win: -1, minX: $0.visibleFrame.minX, maxX: $0.visibleFrame.maxX, y: $0.visibleFrame.minY, winX: $0.visibleFrame.minX)
        }
        guard Store.shared.state.roam,
              let info = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]]
        else { return out }
        let primaryTop = NSScreen.screens.first?.frame.maxY ?? 0
        let me = getpid()
        var fronts: [NSRect] = []       // windows in front of the one being examined
        for w in info {
            guard let layer = w[kCGWindowLayer as String] as? Int, layer == 0,
                  let pid = w[kCGWindowOwnerPID as String] as? Int32, pid != me,
                  let num = w[kCGWindowNumber as String] as? Int,
                  let bd = w[kCGWindowBounds as String] as? NSDictionary,
                  let r = CGRect(dictionaryRepresentation: bd as CFDictionary) else { continue }
            if (w[kCGWindowAlpha as String] as? Double ?? 1) < 0.1 { continue }
            let rect = NSRect(x: r.minX, y: primaryTop - r.maxY, width: r.width, height: r.height)
            defer { fronts.append(rect) }
            guard rect.width >= 160, rect.height >= 100 else { continue }
            let top = rect.maxY
            guard let sc = NSScreen.screens.first(where: { $0.frame.contains(NSPoint(x: rect.midX, y: top - 1)) }) else { continue }
            let vf = sc.visibleFrame
            guard top + dinoHeight <= vf.maxY, top > vf.minY + 80 else { continue }
            // cut away parts of the top edge hidden by windows in front
            var segs: [(CGFloat, CGFloat)] = [(max(rect.minX, vf.minX) + 6, min(rect.maxX, vf.maxX) - 6)]
            for f in fronts where f.minY <= top + dinoHeight * 0.5 && f.maxY >= top - 2 {
                segs = segs.flatMap { seg -> [(CGFloat, CGFloat)] in
                    if f.maxX <= seg.0 || f.minX >= seg.1 { return [seg] }
                    var parts: [(CGFloat, CGFloat)] = []
                    if f.minX > seg.0 { parts.append((seg.0, f.minX)) }
                    if f.maxX < seg.1 { parts.append((f.maxX, seg.1)) }
                    return parts
                }
            }
            for sg in segs where sg.1 - sg.0 >= 70 {
                out.append(Platform(win: num, minX: sg.0, maxX: sg.1, y: top, winX: rect.minX))
            }
        }
        return out
    }
}
