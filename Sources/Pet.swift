import AppKit

// Canvas in sprite units: the 24x24 sprite sits at (4, 6), leaving room above for emotes.
let canvasW = 32
let canvasH = 30
let spriteX = 4.0
let spriteY = 6.0

enum Mode { case egg, hatching, idle, walk, sleep, drag, air, eat }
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
    var stayStill = false          // e.g. while the chat panel is open

    private var pos = NSPoint.zero  // window origin
    private var vx: CGFloat = 0, vy: CGFloat = 0
    private var facingRight = true
    private var modeTime: TimeInterval = 0
    private var idleFor: TimeInterval = 3
    private var walkTarget: CGFloat = 0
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
        pos.y = max(pos.y, groundY())
        if mode != .drag && mode != .air { pos.y = groundY() }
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

    // MARK: Speech

    func say(_ text: String, duration: TimeInterval = 4, speak: Bool = true) {
        bubble.show(text, above: spriteRect, duration: duration)
        if speak { Speaker.speak(text) }
    }

    func celebrate() { celebrateUntil = clock + 1.6; Sound.play("Glass") }

    func petted() {
        guard mode == .idle || mode == .walk || mode == .sleep, clock - lastPet > 3 else { return }
        lastPet = clock
        lastInteraction = Date()
        if mode == .sleep { setMode(.idle) }
        if mode == .walk { setMode(.idle) }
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
        pos.y = groundY()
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
        guard mode != .hatching else { return }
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
        vy = 0
        setMode(.air)
    }

    func jump(_ v: CGFloat) { vy = v * CGFloat(scale) / 4; setMode(.air) }

    func wake() { if mode == .sleep { setMode(.idle) }; lastInteraction = Date() }

    func forceSleep() {
        guard mode == .idle || mode == .walk else { return }
        setMode(.sleep)
    }

    func contextMenu() -> NSMenu? { menuProvider?() }

    func resetToEgg() {
        crack = 0
        eggTimer = 0
        setMode(.egg)
        pos.y = groundY()
        window.setFrameOrigin(pos)
        say("다시 알이 됐어요… 톡톡 두드려 주세요.", duration: 5)
    }

    func comeHere() {
        let vf = NSScreen.main?.visibleFrame ?? currentScreen().visibleFrame
        pos = NSPoint(x: vf.midX - window.frame.width / 2, y: vf.midY)
        window.setFrameOrigin(pos)
        window.orderFrontRegardless()
        vy = 0
        if mode != .egg && mode != .hatching { setMode(.air) }
    }

    private func setMode(_ m: Mode) {
        mode = m
        modeTime = 0
        if m == .idle { idleFor = Double.random(in: 2...6) }
    }

    // MARK: Simulation

    private func tick(_ dt: TimeInterval) {
        clock += dt
        modeTime += dt
        let s = CGFloat(scale)
        let vf = currentScreen().visibleFrame
        let ground = groundY()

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
            if stayStill { modeTime = 0; break }
            if Date().timeIntervalSince(lastInteraction) > 120 && emote == .none { setMode(.sleep); break }
            if modeTime > idleFor {
                if Double.random(in: 0...1) < 0.6 {
                    let minX = vf.minX - CGFloat(spriteX) * s
                    let maxX = vf.maxX - window.frame.width + CGFloat(spriteX) * s
                    walkTarget = CGFloat.random(in: minX...max(minX, maxX))
                    facingRight = walkTarget > pos.x
                    setMode(.walk)
                } else {
                    if Double.random(in: 0...1) < 0.3 { facingRight.toggle() }
                    setMode(.idle)
                }
            }
        case .walk:
            if stayStill { setMode(.idle); break }
            let speed = 9 * s
            let step = speed * CGFloat(dt)
            if abs(walkTarget - pos.x) <= step { pos.x = walkTarget; setMode(.idle) }
            else { pos.x += walkTarget > pos.x ? step : -step }
        case .sleep:
            if emote != .none && emote != .sleep { setMode(.idle) }
        case .drag:
            break
        case .air:
            vy -= 900 * s / 4 * CGFloat(dt)
            pos.y += vy * CGFloat(dt)
            if pos.y <= ground {
                pos.y = ground
                if vy < -260 * s / 4 { vy = -vy * 0.3 } else { vy = 0; setMode(.idle) }
            }
        }

        // keep on screen
        let minX = vf.minX - CGFloat(spriteX) * s
        let maxX = vf.maxX - window.frame.width + CGFloat(spriteX) * s
        if mode != .drag { pos.x = max(minX, min(pos.x, maxX)) }
        if mode != .drag && mode != .air { pos.y = ground }

        if window.frame.origin != pos { window.setFrameOrigin(pos); onMoved?() }
        if bubble.isVisible { bubble.follow(spriteRect) }
        view.needsDisplay = true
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
                out.append(Layer(grid: Int(m * 3) % 4 == 0 ? Sprites.dinoBlink : Sprites.dino, x: spriteX, y: spriteY + 3))
                out.append(Layer(grid: Sprites.eggBottom, x: spriteX, y: spriteY))
                out.append(Layer(grid: Sprites.eggTop, x: spriteX - k * 9, y: spriteY - k * 14, alpha: CGFloat(max(0, 1 - k * 1.1))))
                if m < 1.6 { out += sparkles(phase: m - 1.0) }
            } else {
                let k = min(1, (m - 2.9) / 0.6)
                out.append(Layer(grid: Sprites.dinoHappy, x: spriteX, y: spriteY + 3 * (1 - k)))
                out.append(Layer(grid: Sprites.eggBottomLeft, x: spriteX - k * 6, y: spriteY + k * 2, alpha: CGFloat(1 - k)))
                out.append(Layer(grid: Sprites.eggBottomRight, x: spriteX + k * 6, y: spriteY + k * 2, alpha: CGFloat(1 - k)))
            }
            return out
        case .eat:
            let m = modeTime
            let mouthX = spriteX + 19, mouthY = spriteY + 6
            if m < 0.7 {
                let k = m / 0.7
                out.append(Layer(grid: Sprites.dressed(Sprites.dinoTalk, stage: Companion.stage.level), x: spriteX, y: spriteY))
                out.append(Layer(grid: Sprites.apple, x: mouthX, y: -9 + (mouthY + 9) * k))
            } else {
                let chew = Int(m * 6) % 2 == 0
                let base = chew ? Sprites.dinoTalk : Sprites.dinoHappy
                out.append(Layer(grid: Sprites.dressed(base, stage: Companion.stage.level), x: spriteX, y: spriteY + (chew ? 0 : 1)))
                let eaten = min(1, (m - 0.7) / 1.6)
                let rows = Int(Double(Sprites.apple.h) * eaten)
                let left = Sprites.apple.filtered { x, _ in x >= rows }
                if eaten < 1 { out.append(Layer(grid: left, x: mouthX, y: mouthY)) }
                if m > 2.3 { out.append(Layer(grid: Sprites.heart, x: spriteX + 18, y: 0 - (m - 2.3) * 4)) }
            }
            return out
        default:
            out.append(Layer(grid: Sprites.dressed(dinoFrame(), stage: Companion.stage.level),
                             x: spriteX, y: spriteY + bob(), flip: !facingRight))
        }
        out += emoteLayers()
        if clock < celebrateUntil { out += sparkles(phase: 1.0 - (celebrateUntil - clock) / 1.6 * 0.8) }
        return out
    }

    private func dinoFrame() -> Grid {
        let t = clock
        switch mode {
        case .sleep: return Sprites.dinoSleep
        case .walk: return Int(t * 6) % 2 == 0 ? Sprites.dinoWalk : Sprites.dino
        case .air, .drag: return Sprites.dinoHappy
        default:
            if Date() < talkingUntil { return Int(t * 6) % 2 == 0 ? Sprites.dinoTalk : Sprites.dino }
            if emote == .heart { return Sprites.dinoHappy }
            let blink = t.truncatingRemainder(dividingBy: 3.7) < 0.15
            return blink ? Sprites.dinoBlink : Sprites.dino
        }
    }

    private func bob() -> Double {
        switch mode {
        case .idle: return Int(clock * 2) % 2 == 0 ? 0 : 1
        case .walk: return Int(clock * 6) % 2 == 0 ? 0 : -1
        case .sleep: return Int(clock * 1.2) % 2 == 0 ? 0 : 1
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
