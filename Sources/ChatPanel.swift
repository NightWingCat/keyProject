import AppKit

final class KeyPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

private final class FlatButton: NSButton {
    convenience init(_ title: String, target: AnyObject?, action: Selector, accent: NSColor = hexColor(0x2F3B57)) {
        self.init(frame: .zero)
        self.title = title
        self.target = target
        self.action = action
        isBordered = false
        wantsLayer = true
        layer?.cornerRadius = 7
        layer?.backgroundColor = accent.cgColor
        font = .systemFont(ofSize: 12, weight: .semibold)
        contentTintColor = .white
        attributedTitle = NSAttributedString(string: title, attributes: [.foregroundColor: NSColor.white, .font: font!])
    }
    func setTitleText(_ t: String) {
        title = t
        attributedTitle = NSAttributedString(string: t, attributes: [.foregroundColor: NSColor.white, .font: font!])
    }
    func setAccent(_ c: NSColor) { layer?.backgroundColor = c.cgColor }
}

/// The chat window that opens when the dinosaur is clicked.
final class ChatPanel: NSObject, NSTextFieldDelegate {
    let panel: KeyPanel
    private let header = NSTextField(labelWithString: "")
    private let textView = NSTextView()
    private let scroll = NSScrollView()
    private let input = NSTextField()
    private var sendButton: FlatButton!
    private let approval = NSView()
    private let approvalLabel = NSTextField(wrappingLabelWithString: "")

    var onSend: ((String) -> Void)?
    var onStop: (() -> Void)?
    var onNewChat: (() -> Void)?
    var onClose: (() -> Void)?
    var onApproval: ((_ allow: Bool, _ always: Bool) -> Void)?
    var onChip: ((Int) -> Void)?
    static let chips = ["📖 이야기", "❓ 퀴즈", "🔤 끝말잇기", "🍎 밥 주기"]
    private var chipButtons: [FlatButton] = []

    private let W: CGFloat = 360, H: CGFloat = 470
    private var alwaysButton: FlatButton!
    private let linkButton = NSButton(title: "", target: nil, action: nil)
    private var allowButton: FlatButton!
    private var denyButton: FlatButton!
    /// When set, the approval card is a 3-way choice (0 = apply, 1 = cancel, 2 = again) instead of a tool approval.
    private var choiceMode = false
    var onChoice: ((Int) -> Void)?
    private let statusLabel = NSTextField(labelWithString: "")
    private var statusText: String?
    private var statusTimer: Timer?
    private var statusDots = 0
    var onDropImage: ((Data) -> Void)?

    var isOpen: Bool { panel.isVisible }
    var isEmpty: Bool { textView.string.isEmpty }
    var cardVisible: Bool { !approval.isHidden }

    override init() {
        panel = KeyPanel(contentRect: NSRect(x: 0, y: 0, width: 360, height: 470),
                         styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        super.init()
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.hidesOnDeactivate = false
        panel.isMovableByWindowBackground = true
        build()
    }

    private func build() {
        let bg = DropEffectView(frame: NSRect(x: 0, y: 0, width: W, height: H))
        bg.onImage = { [weak self] data in self?.onDropImage?(data) }
        bg.material = .hudWindow
        bg.state = .active
        bg.blendingMode = .behindWindow
        bg.wantsLayer = true
        bg.layer?.cornerRadius = 16
        bg.layer?.masksToBounds = true
        bg.layer?.borderWidth = 1
        bg.layer?.borderColor = hexColor(0x6CC24A, 0.6).cgColor
        panel.contentView = bg

        header.frame = NSRect(x: 16, y: H - 38, width: 190, height: 22)
        header.font = .systemFont(ofSize: 15, weight: .bold)
        header.textColor = .white
        bg.addSubview(header)

        let newChat = FlatButton("새 대화", target: self, action: #selector(newChatTapped))
        newChat.frame = NSRect(x: W - 120, y: H - 40, width: 64, height: 26)
        bg.addSubview(newChat)
        let close = FlatButton("닫기", target: self, action: #selector(closeTapped))
        close.frame = NSRect(x: W - 52, y: H - 40, width: 40, height: 26)
        bg.addSubview(close)

        scroll.frame = NSRect(x: 12, y: 108, width: W - 24, height: H - 158)
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = false
        scroll.borderType = .noBorder
        textView.frame = NSRect(x: 0, y: 0, width: scroll.contentSize.width, height: scroll.contentSize.height)
        textView.isEditable = false
        textView.isSelectable = true
        textView.drawsBackground = false
        textView.textContainerInset = NSSize(width: 4, height: 6)
        textView.autoresizingMask = [.width]
        textView.isVerticallyResizable = true
        textView.textContainer?.widthTracksTextView = true
        scroll.documentView = textView
        bg.addSubview(scroll)

        input.frame = NSRect(x: 12, y: 16, width: W - 138, height: 30)
        input.placeholderString = "말 걸기… 🎤 누르면 말로 해도 돼"
        input.font = .systemFont(ofSize: 14)
        input.focusRingType = .none
        input.bezelStyle = .roundedBezel
        input.delegate = self
        input.target = self
        input.action = #selector(sendTapped)
        bg.addSubview(input)

        let chipW = (W - 24 - 18) / 4
        for (i, title) in ChatPanel.chips.enumerated() {
            let b = FlatButton(title, target: self, action: #selector(chipTapped(_:)), accent: hexColor(0x34456B))
            b.tag = i
            b.frame = NSRect(x: 12 + CGFloat(i) * (chipW + 6), y: 54, width: chipW, height: 28)
            bg.addSubview(b)
            chipButtons.append(b)
        }

        let mic = FlatButton("🎤", target: self, action: #selector(micTapped), accent: hexColor(0x6B3FA0))
        mic.frame = NSRect(x: W - 120, y: 16, width: 36, height: 30)
        mic.toolTip = "말로 하기 (받아쓰기)"
        bg.addSubview(mic)

        sendButton = FlatButton("보내기", target: self, action: #selector(sendTapped), accent: hexColor(0x3F8F35))
        sendButton.frame = NSRect(x: W - 78, y: 16, width: 66, height: 30)
        bg.addSubview(sendButton)

        // one-line status ("🦖 디노 작업 중… · 살펴보는 중") — tool steps never go into the transcript
        statusLabel.frame = NSRect(x: 16, y: 86, width: W - 32, height: 18)
        statusLabel.font = .systemFont(ofSize: 12, weight: .medium)
        statusLabel.textColor = hexColor(0xC8E6A0)
        statusLabel.lineBreakMode = .byTruncatingTail
        statusLabel.isHidden = true
        bg.addSubview(statusLabel)

        // approval card (overlays the bottom of the transcript)
        approval.frame = NSRect(x: 12, y: 86, width: W - 24, height: 120)
        approval.wantsLayer = true
        approval.layer?.cornerRadius = 10
        approval.layer?.backgroundColor = hexColor(0x2A2412, 0.97).cgColor
        approval.layer?.borderColor = hexColor(0xFFB43B).cgColor
        approval.layer?.borderWidth = 1.5
        approval.isHidden = true
        approvalLabel.frame = NSRect(x: 10, y: 42, width: W - 44, height: 70)
        approvalLabel.font = .systemFont(ofSize: 12)
        approvalLabel.textColor = .white
        approvalLabel.maximumNumberOfLines = 0
        approvalLabel.lineBreakMode = .byTruncatingTail
        approval.addSubview(approvalLabel)
        let allow = FlatButton("허용", target: self, action: #selector(allowTapped), accent: hexColor(0x3F8F35))
        allowButton = allow
        allow.frame = NSRect(x: 10, y: 8, width: 70, height: 28)
        let deny = FlatButton("거부", target: self, action: #selector(denyTapped), accent: hexColor(0x9B2F3A))
        denyButton = deny
        deny.frame = NSRect(x: 86, y: 8, width: 70, height: 28)
        alwaysButton = FlatButton("이 대화에서 항상 허용", target: self, action: #selector(alwaysTapped), accent: hexColor(0x5A4A20))
        alwaysButton.frame = NSRect(x: 162, y: 8, width: W - 196, height: 28)
        approval.addSubview(allow); approval.addSubview(deny); approval.addSubview(alwaysButton)
        linkButton.isBordered = false
        linkButton.target = self
        linkButton.action = #selector(linkTapped)
        linkButton.isHidden = true
        approval.addSubview(linkButton)
        bg.addSubview(approval)

        refreshHeader()
    }

    func refreshHeader() {
        let s = Store.shared.state
        let age = Store.shared.ageDays
        header.stringValue = "🦖 \(s.name)" + (s.hatched ? "  \(Companion.stage.name) \(Companion.heartsText)" : "")
        header.toolTip = "함께한 지 \(age + 1)일째 · 우정 \(s.bond)점"
    }

    // MARK: Show / hide

    func open(near anchor: NSRect) {
        refreshHeader()
        position(near: anchor)
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(input)
    }

    func close() { panel.orderOut(nil) }

    func position(near anchor: NSRect) {
        let screen = NSScreen.screens.first(where: { $0.frame.intersects(anchor) }) ?? NSScreen.main!
        let vf = screen.visibleFrame
        var x = anchor.midX - W / 2
        x = max(vf.minX + 8, min(x, vf.maxX - W - 8))
        var y = anchor.maxY + 6
        if y + H > vf.maxY { y = vf.maxY - H - 8 }
        panel.setFrameOrigin(NSPoint(x: x, y: y))
    }

    // MARK: Transcript

    enum Role { case me, dino, tool, error, system }

    func append(role: Role, _ text: String) {
        let color: NSColor, prefix: String, font: NSFont
        switch role {
        case .me: color = hexColor(0x9CC8FF); prefix = "나  "; font = .systemFont(ofSize: 15, weight: .medium)
        case .dino: color = .white; prefix = "🦖  "; font = .systemFont(ofSize: 15)
        case .tool: color = hexColor(0xB9B9B9); prefix = "🔧  "; font = .monospacedSystemFont(ofSize: 11, weight: .regular)
        case .error: color = hexColor(0xFF8A8A); prefix = "⚠️  "; font = .systemFont(ofSize: 12)
        case .system: color = hexColor(0xC8E6A0); prefix = ""; font = .systemFont(ofSize: 12, weight: .medium)
        }
        let para = NSMutableParagraphStyle()
        para.paragraphSpacing = 8
        para.headIndent = 22
        let s = NSAttributedString(string: (textView.string.isEmpty ? "" : "\n") + prefix + text,
                                   attributes: [.foregroundColor: color, .font: font, .paragraphStyle: para])
        textView.textStorage?.append(s)
        textView.scrollToEndOfDocument(nil)
    }

    /// "OO님 디노: …" with that friend's look as a little icon.
    func appendFriend(icon: NSImage, name: String, _ text: String) {
        let para = NSMutableParagraphStyle()
        para.paragraphSpacing = 8
        para.headIndent = 22
        let out = NSMutableAttributedString(string: textView.string.isEmpty ? "" : "\n")
        let att = NSTextAttachment()
        att.image = icon
        att.bounds = NSRect(x: 0, y: -4, width: 18, height: 18)
        out.append(NSAttributedString(attachment: att))
        out.append(NSAttributedString(string: "  \(name)님 디노: \(text)", attributes: [.foregroundColor: hexColor(0xFFD98A), .font: NSFont.systemFont(ofSize: 14)]))
        out.addAttribute(.paragraphStyle, value: para, range: NSRange(location: 0, length: out.length))
        textView.textStorage?.append(out)
        textView.scrollToEndOfDocument(nil)
    }

    func clearTranscript() { textView.string = "" }

    /// Shows (or with nil hides) the one-line status above the input, with animated dots.
    /// `details` (this turn's steps) appear as a tooltip.
    func setStatus(_ text: String?, details: String? = nil) {
        statusText = text
        statusLabel.toolTip = details
        guard text != nil else { statusTimer?.invalidate(); statusTimer = nil; statusLabel.isHidden = true; return }
        statusLabel.isHidden = false
        renderStatus()
        if statusTimer == nil {
            statusTimer = Timer.scheduledTimer(withTimeInterval: 0.45, repeats: true) { [weak self] _ in
                guard let self else { return }
                self.statusDots = (self.statusDots + 1) % 4
                self.renderStatus()
            }
        }
    }
    private func renderStatus() {
        guard let t = statusText else { return }
        statusLabel.stringValue = "🦖 디노 작업 중" + String(repeating: ".", count: statusDots + 1) + " · " + t
    }

    func setBusy(_ busy: Bool) {
        sendButton.setTitleText(busy ? "중지" : "보내기")
        sendButton.setAccent(busy ? hexColor(0x9B2F3A) : hexColor(0x3F8F35))
    }

    private var busyState: Bool { sendButton.title == "중지" }

    func showApproval(tool: String, summary: String) {
        choiceMode = false
        approvalLabel.toolTip = nil
        alwaysButton.isHidden = false
        linkButton.isHidden = true
        allowButton.setTitleText("허용"); denyButton.setTitleText("거부")
        approvalLabel.stringValue = "\(ChatPanel.friendly(tool)) 해도 될까?\n자세히: \(summary)"
        alwaysButton.setTitleText("이 대화에서 항상 허용")
        approval.isHidden = false
        layoutCard()
    }

    func hideApproval() { approval.isHidden = true; choiceMode = false; linkButton.isHidden = true }

    /// "이 모습으로 바꿀까?" [적용] [취소] [다시]
    func showChoice(_ text: String) {
        choiceMode = true
        approvalLabel.toolTip = nil
        alwaysButton.isHidden = false
        linkButton.isHidden = true
        approvalLabel.stringValue = text
        allowButton.setTitleText("적용"); denyButton.setTitleText("취소"); alwaysButton.setTitleText("다시 그려 줘")
        approval.isHidden = false
        layoutCard()
    }

    /// AI connection card: [primary] [나중에] [다시 확인]. `details` (commands, error text) only as a tooltip.
    func showConnect(_ text: String, primary: String, details: String?) {
        showCard(text, primary, "나중에", "다시 확인", details: details, link: "다른 AI를 쓰고 있다면?")
    }

    /// A 2–3 button choice card (index 0, 1, 2 → onChoice). `details` only as a tooltip.
    func showCard(_ text: String, _ b0: String, _ b1: String, _ b2: String?, details: String? = nil, link: String? = nil) {
        choiceMode = true
        linkButton.isHidden = link == nil
        linkButton.attributedTitle = NSAttributedString(string: link ?? "", attributes: [
            .foregroundColor: hexColor(0x9CC8FF), .underlineStyle: NSUnderlineStyle.single.rawValue, .font: NSFont.systemFont(ofSize: 11)])
        approvalLabel.stringValue = text + (details == nil ? "" : "\nⓘ 자세히 보기: 여기에 마우스를 올려 봐")
        approvalLabel.toolTip = details
        allowButton.setTitleText(b0); denyButton.setTitleText(b1); alwaysButton.setTitleText(b2 ?? "")
        alwaysButton.isHidden = b2 == nil
        approval.isHidden = false
        layoutCard()
    }

    /// Buttons grow with their text and wrap to new rows; the card grows upward to fit the text (max 60% of the panel).
    private func layoutCard() {
        let inner = approval.frame.width - 20
        var rows: [[FlatButton]] = [[]], rowW: CGFloat = 0
        for b in [allowButton!, denyButton!, alwaysButton!] where !b.isHidden {
            let w = max(70, ceil(b.attributedTitle.size().width) + 24)
            b.frame.size = NSSize(width: w, height: 28)
            if rowW > 0 && rowW + 6 + w > inner { rows.append([]); rowW = 0 }
            rows[rows.count - 1].append(b)
            rowW += (rowW > 0 ? 6 : 0) + w
        }
        let linkH: CGFloat = linkButton.isHidden ? 0 : 20
        let rowsH = CGFloat(rows.count) * 34 + linkH
        if !linkButton.isHidden { linkButton.sizeToFit(); linkButton.frame.origin = NSPoint(x: 10, y: 6) }
        var textH = ceil(approvalLabel.cell?.cellSize(forBounds: NSRect(x: 0, y: 0, width: inner, height: 10_000)).height ?? 40)
        let maxH = H * 0.6
        textH = min(textH, maxH - rowsH - 16)
        let cardH = textH + rowsH + 16
        approval.frame = NSRect(x: approval.frame.minX, y: 86, width: approval.frame.width, height: cardH)
        var y: CGFloat = 8 + linkH + CGFloat(rows.count - 1) * 34
        for row in rows {
            var x: CGFloat = 10
            for b in row { b.frame.origin = NSPoint(x: x, y: y); x += b.frame.width + 6 }
            y -= 34
        }
        approvalLabel.frame = NSRect(x: 10, y: rowsH + 8, width: inner, height: textH)
    }

    // test hooks (DINOPET_DEMO)
    var demoText: String { textView.string + (approval.isHidden ? "" : "\n[카드] " + approvalLabel.stringValue + " | " + allowButton.title + " / " + denyButton.title + " / " + alwaysButton.title + (linkButton.isHidden ? "" : " / (링크) " + linkButton.title)) }
    func demoChoose(_ i: Int) { [allowTapped, denyTapped, alwaysTapped, linkTapped][i]() }

    // MARK: Actions

    @objc private func sendTapped() {
        if busyState && input.stringValue.trimmingCharacters(in: .whitespaces).isEmpty { onStop?(); return }
        let text = input.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        if busyState { return } // wait until the current answer finishes
        input.stringValue = ""
        append(role: .me, text)
        onSend?(text)
    }

    /// Starts macOS dictation in the input field so children can talk instead of type.
    @objc private func micTapped() {
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(input)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) {
            NSApp.sendAction(Selector(("startDictation:")), to: nil, from: self)
        }
    }

    @objc private func chipTapped(_ sender: NSButton) {
        if busyState { return }
        onChip?(sender.tag)
    }

    @objc private func newChatTapped() { clearTranscript(); hideApproval(); onNewChat?() }
    @objc private func closeTapped() { close(); onClose?() }
    @objc private func allowTapped() { choose(0) { self.onApproval?(true, false) } }
    @objc private func denyTapped() { choose(1) { self.onApproval?(false, false) } }
    @objc private func alwaysTapped() { choose(2) { self.onApproval?(true, true) } }
    @objc private func linkTapped() { choose(3) {} }
    private func choose(_ i: Int, approval: () -> Void) {
        let wasChoice = choiceMode
        hideApproval()
        if wasChoice { onChoice?(i) } else { approval() }
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy sel: Selector) -> Bool {
        if sel == #selector(NSResponder.cancelOperation(_:)) { closeTapped(); return true }
        return false
    }
}


/// Chat background that accepts a dropped image file (or image data) for "외형 바꾸기".
final class DropEffectView: NSVisualEffectView {
    var onImage: ((Data) -> Void)?
    override init(frame: NSRect) {
        super.init(frame: frame)
        registerForDraggedTypes([.fileURL, .png, .tiff])
    }
    required init?(coder: NSCoder) { fatalError() }

    private func image(from info: NSDraggingInfo) -> NSImage? {
        let pb = info.draggingPasteboard
        if let urls = pb.readObjects(forClasses: [NSURL.self], options: [.urlReadingContentsConformToTypes: ["public.image"]]) as? [URL],
           let u = urls.first { return NSImage(contentsOf: u) }
        return NSImage(pasteboard: pb)
    }
    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation { image(from: sender) != nil ? .copy : [] }
    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        guard let img = image(from: sender), let data = Designer.pngData(img) else { return false }
        onImage?(data)
        return true
    }
}


extension ChatPanel {
    /// Tool name → friendly words (no commands, paths or coordinates).
    static func friendly(_ tool: String) -> String {
        switch tool {
        case "Read", "Glob", "Grep", "LS": return "살펴보기"
        case "Bash", "PowerShell": return "컴퓨터에서 하기"
        case "Write", "Edit", "MultiEdit", "NotebookEdit": return "적기"
        case "WebFetch", "WebSearch": return "찾아보기"
        default: return "작업하기"
        }
    }
    static func friendlyDoing(_ tool: String) -> String {
        switch tool {
        case "Read", "Glob", "Grep", "LS": return "살펴보는 중"
        case "Bash", "PowerShell": return "컴퓨터에서 하는 중"
        case "Write", "Edit", "MultiEdit", "NotebookEdit": return "적는 중"
        case "WebFetch", "WebSearch": return "찾아보는 중"
        default: return "작업 중"
        }
    }
}
