import AppKit

// MARK: - Command-line helpers (used by build.sh, no UI)

let cli = CommandLine.arguments
func writePNG(_ rep: NSBitmapImageRep, _ path: String) {
    try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: path))
}
if let i = cli.firstIndex(of: "--export-icon"), i + 1 < cli.count {
    writePNG(appIconRep(size: 1024), cli[i + 1])
    exit(0)
}
if let i = cli.firstIndex(of: "--export-sprites"), i + 1 < cli.count {
    let dir = cli[i + 1]
    try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
    let sheet: [(String, Grid)] = [
        ("egg", Sprites.egg), ("egg_crack1", Sprites.crackedEgg(1)), ("egg_crack3", Sprites.crackedEgg(3)),
        ("egg_top", Sprites.eggTop), ("egg_bottom", Sprites.eggBottom),
        ("dino", Sprites.dino), ("dino_blink", Sprites.dinoBlink), ("dino_walk", Sprites.dinoWalk),
        ("dino_talk", Sprites.dinoTalk), ("dino_happy", Sprites.dinoHappy), ("dino_sleep", Sprites.dinoSleep),
    ]
    // contact sheet: all frames side by side on a light background
    let cols = sheet.count
    let rep = renderImage(sheet.enumerated().map { Layer(grid: $0.element.1, x: Double($0.offset * 26 + 1), y: 1) },
                          canvasW: cols * 26, canvasH: 26, scale: 8) { ctx, r in
        ctx.setFillColor(hexColor(0xDDE3EA).cgColor); ctx.fill(r)
    }
    writePNG(rep, dir + "/sheet.png")
    // hatchling-in-shell composite
    let hatch = renderImage([Layer(grid: Sprites.dino, x: 1, y: 4), Layer(grid: Sprites.eggBottom, x: 1, y: 1)],
                            canvasW: 26, canvasH: 26, scale: 8) { ctx, r in ctx.setFillColor(hexColor(0xDDE3EA).cgColor); ctx.fill(r) }
    writePNG(hatch, dir + "/hatch.png")
    exit(0)
}

// Headless check of the Claude bridge: auto-approves tool calls and prints events.
if let i = cli.firstIndex(of: "--brain-test"), i + 1 < cli.count {
    let saved = Store.shared.state.sessionId
    Store.shared.state.sessionId = nil
    let b = Brain()
    b.onEvent = { e in
        print("EVENT:", e)
        switch e {
        case .permission(let id, _, let input, _): b.respond(requestId: id, allow: true, input: input)
        case .done(let isError, _): b.shutdown(); Store.shared.state.sessionId = saved; exit(isError ? 1 : 0)
        case .failed: Store.shared.state.sessionId = saved; exit(1)
        default: break
        }
    }
    b.send(cli[i + 1])
    RunLoop.main.run()
}

// MARK: - App

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    let store = Store.shared
    var pet: PetController!
    let chat = ChatPanel()
    let brain = Brain()
    var statusItem: NSStatusItem!
    private var pendingPermission: (id: String, tool: String, input: [String: Any])?

    func applicationDidFinishLaunching(_ note: Notification) {
        NSApp.setActivationPolicy(.accessory)
        pet = PetController()
        pet.onClick = { [weak self] in self?.toggleChat() }
        pet.menuProvider = { [weak self] in self?.buildMenu() ?? NSMenu() }
        pet.onMoved = { [weak self] in
            guard let self, self.chat.isOpen else { return }
            self.chat.position(near: self.pet.spriteRect)
        }
        pet.start()

        chat.onSend = { [weak self] text in self?.send(text) }
        chat.onStop = { [weak self] in self?.brain.interrupt() }
        chat.onNewChat = { [weak self] in
            self?.brain.reset()
            self?.chat.setBusy(false)
            self?.pet.emote = .none
            self?.chat.append(role: .system, "새 대화를 시작했어.")
        }
        chat.onClose = { [weak self] in self?.pet.stayStill = false }
        chat.onApproval = { [weak self] allow, always in self?.answerPermission(allow: allow, always: always) }

        brain.onEvent = { [weak self] e in self?.handle(e) }

        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        statusItem.button?.image = statusBarImage()
        statusItem.button?.image?.size = NSSize(width: 20, height: 20)
        let menu = NSMenu()
        menu.delegate = self
        statusItem.menu = menu
    }

    func applicationWillTerminate(_ note: Notification) { brain.shutdown() }

    // MARK: Chat

    func toggleChat() {
        guard store.state.hatched else { return }
        if chat.isOpen { chat.close(); pet.stayStill = false }
        else { openChat() }
    }

    func openChat() {
        guard store.state.hatched else { pet.say("아직 알 속이에요… 톡톡 두드려 주세요!"); return }
        pet.wake()
        pet.stayStill = true
        chat.open(near: pet.spriteRect)
    }

    func send(_ text: String) {
        pet.emote = .think
        chat.setBusy(true)
        brain.send(text)
    }

    private func handle(_ e: Brain.Event) {
        switch e {
        case .text(let t):
            chat.append(role: .dino, t)
            pet.talkingUntil = Date().addingTimeInterval(min(4, 0.8 + Double(t.count) / 40))
            if !chat.isOpen { pet.say(String(t.prefix(140)), duration: 6) }
        case .tool(let name, let summary):
            chat.append(role: .tool, "\(name): \(summary.prefix(200))")
        case .toolError(let msg):
            chat.append(role: .error, msg)
        case .permission(let id, let tool, let input, let summary):
            pendingPermission = (id, tool, input)
            pet.emote = .bang
            Sound.play("Ping")
            if !chat.isOpen { openChat() }
            chat.showApproval(tool: tool, summary: String(summary.prefix(400)))
        case .done(let isError, let message):
            chat.setBusy(false)
            chat.hideApproval()
            pendingPermission = nil
            if isError, let m = message, !m.isEmpty { chat.append(role: .error, m) }
            pet.emote = isError ? .none : .heart
            DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { [weak self] in
                if self?.pet.emote == .heart { self?.pet.emote = .none }
            }
        case .failed(let msg):
            chat.setBusy(false)
            chat.hideApproval()
            pendingPermission = nil
            pet.emote = .none
            if !chat.isOpen { openChat() }
            chat.append(role: .error, msg)
        }
    }

    private func answerPermission(allow: Bool, always: Bool) {
        guard let p = pendingPermission else { return }
        pendingPermission = nil
        if always { brain.sessionAllowed.insert(p.tool) }
        brain.respond(requestId: p.id, allow: allow, input: p.input)
        pet.emote = .think
        chat.append(role: .system, allow ? "→ 허용했어" + (always ? " (이 대화 동안 \(p.tool) 항상 허용)" : "") : "→ 거부했어")
    }

    // MARK: Menus

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        for item in buildMenu().items { item.menu?.removeItem(item); menu.addItem(item) }
    }

    func buildMenu() -> NSMenu {
        let m = NSMenu()
        let s = store.state
        let title = s.hatched ? "🦖 \(s.name) — \(store.ageDays + 1)일째" : "🥚 아직 알 속"
        let head = NSMenuItem(title: title, action: nil, keyEquivalent: ""); head.isEnabled = false
        m.addItem(head)
        m.addItem(.separator())
        m.addItem(item("대화하기", #selector(menuChat)))
        m.addItem(item("여기로 와!", #selector(menuCome)))
        m.addItem(item("재우기 / 깨우기", #selector(menuSleep)))
        m.addItem(.separator())
        let size = NSMenuItem(title: "크기", action: nil, keyEquivalent: "")
        let sub = NSMenu()
        for (label, v) in [("작게", 3), ("보통", 4), ("크게", 6)] {
            let it = item(label, #selector(menuSize(_:)))
            it.tag = v
            it.state = s.scale == v ? .on : .off
            sub.addItem(it)
        }
        size.submenu = sub
        m.addItem(size)
        let snd = item("소리", #selector(menuSound)); snd.state = s.sound ? .on : .off
        m.addItem(snd)
        m.addItem(item("이름 바꾸기…", #selector(menuRename)))
        m.addItem(item("알부터 다시 시작…", #selector(menuReset)))
        m.addItem(.separator())
        m.addItem(item("종료", #selector(menuQuit)))
        return m
    }

    private func item(_ title: String, _ sel: Selector) -> NSMenuItem {
        let it = NSMenuItem(title: title, action: sel, keyEquivalent: "")
        it.target = self
        return it
    }

    @objc func menuChat() { openChat() }
    @objc func menuCome() { pet.comeHere() }
    @objc func menuSleep() {
        if pet.mode == .sleep { pet.wake() } else { pet.say("Zzz… 잘 자!", duration: 2); pet.forceSleep() }
    }
    @objc func menuSize(_ sender: NSMenuItem) { store.state.scale = sender.tag; pet.resize() }
    @objc func menuSound() { store.state.sound.toggle() }
    @objc func menuQuit() { NSApp.terminate(nil) }

    @objc func menuRename() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "공룡 이름 짓기"
        alert.informativeText = "새 이름은 다음 대화부터 기억해요."
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 220, height: 24))
        field.stringValue = store.state.name
        alert.accessoryView = field
        alert.addButton(withTitle: "저장")
        alert.addButton(withTitle: "취소")
        alert.window.initialFirstResponder = field
        if alert.runModal() == .alertFirstButtonReturn {
            let name = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !name.isEmpty else { return }
            store.state.name = name
            brain.reset()
            chat.refreshHeader()
            pet.say("이제 내 이름은 \(name)야!", duration: 3)
        }
    }

    @objc func menuReset() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "알부터 다시 시작할까요?"
        alert.informativeText = "공룡이 다시 알로 돌아가고 대화 기록이 초기화돼요."
        alert.addButton(withTitle: "다시 시작")
        alert.addButton(withTitle: "취소")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        brain.reset()
        chat.close()
        chat.clearTranscript()
        store.state.hatched = false
        store.state.bornAt = nil
        pet.stayStill = false
        pet.resetToEgg()
    }
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.run()
