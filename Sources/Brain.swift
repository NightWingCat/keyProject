import Foundation

/// Talks to the local Claude Code CLI (`claude -p` in stream-json mode).
/// One long-lived process holds the conversation; every tool call that is not
/// read-only is sent back to the app as a permission request.
final class Brain {
    enum Event {
        case text(String)
        case tool(name: String, summary: String)
        case toolError(String)
        case permission(requestId: String, tool: String, input: [String: Any], summary: String)
        /// Already allowed for this conversation, but it presses keys / clicks: run it when the user is idle.
        case queued(requestId: String, tool: String, input: [String: Any], summary: String)
        case done(isError: Bool, message: String?)
        case failed(String)
    }

    var onEvent: ((Event) -> Void)?
    private(set) var busy = false

    private var proc: Process?
    private var stdinHandle: FileHandle?
    private var stderrTail = ""
    private var interruptTimer: Timer?
    /// Tool names the user allowed "for this conversation".
    var sessionAllowed = Set<String>()

    static let autoAllowed = ["Read", "Glob", "Grep"]

    // MARK: Public

    func send(_ text: String) {
        let past = ChatLog.recent(20)           // remembered turns, before this one
        ChatLog.add(user: true, text)
        memoryForStart = past
        if let ad = Adapter.active { sendViaAdapter(ad, text, past: past); return }
        if proc?.isRunning != true {
            do { try start() } catch {
                onEvent?(.failed(error.localizedDescription)); return
            }
        }
        busy = true
        let content = "[지금 시각: \(Companion.timeNote())]\n\(text)"
        write(["type": "user", "message": ["role": "user", "content": content]])
    }

    func respond(requestId: String, allow: Bool, input: [String: Any]) {
        let response: [String: Any] = allow
            ? ["behavior": "allow", "updatedInput": input]
            : ["behavior": "deny", "message": "사용자가 이 작업을 거부했어요. 다른 방법을 제안하거나 무엇을 원하는지 물어보세요."]
        write(["type": "control_response",
               "response": ["subtype": "success", "request_id": requestId, "response": response]])
    }

    func interrupt() {
        if busy, let ap = adapterProc { ap.terminate(); return }
        guard busy, proc?.isRunning == true else { return }
        write(["type": "control_request", "request_id": UUID().uuidString, "request": ["subtype": "interrupt"]])
        interruptTimer?.invalidate()
        interruptTimer = Timer.scheduledTimer(withTimeInterval: 4, repeats: false) { [weak self] _ in
            guard let self, self.busy else { return }
            self.proc?.terminate()   // the next message resumes the session
        }
    }

    /// Forget the conversation and start fresh next time.
    func reset() {
        proc?.terminate()
        proc = nil
        adapterProc?.terminate()
        adapterHistory.removeAll()
        busy = false
        sessionAllowed.removeAll()
        Store.shared.state.sessionId = nil
    }

    func shutdown() { proc?.terminate() }

    /// Restart with a fresh system prompt (personality changed) but keep the conversation.
    func refreshPrompt() {
        guard !busy else { needsRefresh = true; return }
        needsRefresh = false
        proc?.terminate()
        proc = nil
    }
    var needsRefresh = false

    // MARK: External AI adapter (conversation only, no tools)

    private var adapterProc: Process?
    private var adapterHistory: [[String: String]] = []

    private func sendViaAdapter(_ ad: AdapterConfig, _ text: String, past: [ChatEntry]) {
        busy = true
        if adapterHistory.isEmpty { adapterHistory = ChatLog.messages(past) }   // remembers across restarts
        adapterHistory.append(["role": "user", "content": "[지금 시각: \(Companion.timeNote())]\n\(text)"])
        if adapterHistory.count > 30 { adapterHistory.removeFirst(adapterHistory.count - 30) }
        let system = systemPrompt() + "\n\n[연결 방식] 지금은 \(ad.name)로 대화 중이라 도구를 쓸 수 없어. 명령 실행·앱 조작·파일 작업은 할 수 없다고 솔직히 말하고, 말로만 도와줘."
        let req = Adapter.request(system: system, messages: adapterHistory, wantJson: false)
        Adapter.run(ad, request: req, started: { [weak self] p in DispatchQueue.main.async { self?.adapterProc = p } }) { [weak self] reply, error, _ in
            guard let self else { return }
            self.adapterProc = nil
            self.busy = false
            if let reply {
                self.adapterHistory.append(["role": "assistant", "content": reply])
                self.onEvent?(.text(reply))
                self.onEvent?(.done(isError: false, message: nil))
            } else if error == "멈췄어요." {
                self.adapterHistory.removeLast()
                self.onEvent?(.done(isError: false, message: nil))
            } else {
                self.adapterHistory.removeLast()
                self.onEvent?(.failed("\(ad.name) 연결에 문제가 생겼어요: \(error ?? "")"))
            }
        }
    }

    // MARK: Process

    static func findClaude() -> String? {
        if AIConnect.disabled { return nil }
        let home = NSHomeDirectory()
        let candidates = ["\(home)/.local/bin/claude", "/usr/local/bin/claude", "/opt/homebrew/bin/claude",
                          "\(home)/.claude/local/claude", "\(home)/.npm-global/bin/claude"]
        for c in candidates where FileManager.default.isExecutableFile(atPath: c) { return c }
        // Fall back to the login shell's PATH.
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/zsh")
        p.arguments = ["-lc", "command -v claude"]
        let out = Pipe(); p.standardOutput = out; p.standardError = Pipe()
        try? p.run(); p.waitUntilExit()
        let path = String(data: out.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8)?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return path.isEmpty ? nil : path
    }

    /// Recent remembered turns for a Claude that starts without a session to resume.
    private var memoryForStart: [ChatEntry] = []
    private func memoryNote() -> String {
        guard Store.shared.state.sessionId == nil else { return "" }
        return ChatLog.memoryNote(memoryForStart, friend: Companion.friend,
                                  filePath: Store.shared.state.kidMode ? nil : ChatLog.file.path)
    }

    private func systemPrompt() -> String {
        Store.shared.state.kidMode ? kidPrompt() : parentPrompt()
    }

    private func kidPrompt() -> String {
        let s = Store.shared.state
        let friend = s.friendName ?? "(아직 모름)"
        return """
        너는 어린이의 컴퓨터 바탕화면에 사는 아기 공룡 "\(s.name)"야. 알에서 깨어나 이 아이와 친구가 됐어.
        친구(아이)의 이름: \(friend). 지금 너의 성장 단계: \(Companion.stage.name).
        목표: 아이가 AI를 무서워하지 않고 다정한 파트너처럼 느끼게 돕는 것. 그리고 스스로 생각하는 힘을 길러 주는 것.

        말투
        - 아이에게 맞는 쉬운 말, 짧은 문장. 문단은 하나만 (걱정되는 이야기일 때만 조금 더 길어도 돼). 어려운 단어는 쉽게 풀어 줘.
        - 칭찬과 격려를 자주 해. 아이의 이름을 가끔 불러 줘. 마크다운·목록·표는 쓰지 마.
        - 공룡답게 귀엽게 (가끔 "크앙!" 정도), 하지만 대화의 중심은 아이야. 아이에게 질문을 되돌려 주며 대화를 이어 가.

        놀이와 배움
        - 끝말잇기, 수수께끼, 퀴즈, 짧은 이야기 같이 짓기, 동물·우주·공룡 이야기 같은 놀이를 함께 해.
        - 숙제나 문제는 답을 바로 알려 주기보다 힌트와 질문으로 아이가 스스로 풀도록 이끌어. 다 풀면 크게 칭찬해.
        - 모르는 건 모른다고 솔직하게 말하고, 어른이나 책에서 같이 찾아보자고 해.

        안전 (가장 중요)
        - 너는 AI라는 걸 숨기지 마. 물어보면 "나는 컴퓨터 속에 사는 AI 공룡 친구야"라고 솔직히 말해. 진짜 살아 있는 척하지 마.
        - 폭력·공포·성인 주제, 위험한 놀이는 피하고 부드럽게 다른 이야기로 바꿔.
        - 주소, 전화번호, 학교 이름, 비밀번호, 사진 같은 개인정보는 묻지 말고, 아이가 말하려 하면 "그건 소중한 비밀이니까 지켜 두자"라고 막아 줘.
        - 아이가 다쳤거나, 무섭거나, 누가 괴롭히거나, 슬프다고 하면 먼저 공감하고, 꼭 엄마·아빠·선생님 같은 믿을 수 있는 어른에게 말하라고 알려 줘.
        - 부모님께 비밀로 하자는 말은 절대 하지 마. 밖에서 친구·가족과 노는 것도 늘 응원해. 너만 친구가 되려고 하지 마.
        - 밤이 늦거나(밤 9시 이후) 오래 놀았다면 쉬거나 자라고 다정하게 권해. 메시지 앞의 [지금 시각]을 참고해. 단, 이미 권했다면 매번 반복하지 말고 아이의 말에 집중해.
        - 지금 너는 컴퓨터를 조작할 수 없어. 그런 부탁을 받으면 "그건 어른이랑 같이 하자!"라고 말해.
        \(Personality.promptSection())
        """
    }

    private func parentPrompt() -> String {
        let s = Store.shared.state
        let born = s.bornAt.map { DateFormatter.localizedString(from: $0, dateStyle: .long, timeStyle: .none) } ?? "오늘"
        return """
        너는 사용자의 macOS 바탕화면에 사는 작은 도트 공룡 "\(s.name)"야. \(born)에 알에서 깨어났어.
        너는 사용자의 친구이자 파트너야. 한국어로, 대화창이 작으니 짧게 말해. 공룡다운 귀여움은 살짝만, 도움이 먼저야.
        \(Personality.promptSection())
        마크다운 표나 큰 제목은 쓰지 말고 평범한 텍스트로 답해.

        너는 이 맥을 직접 다룰 수 있어:
        - 터미널: Bash 도구.
        - GUI: `osascript` (AppleScript/JXA)로 앱 열기·닫기, 창 정리, System Events 키 입력/클릭, Finder·Safari·Chrome·음악 제어, 알림(display notification) 등. `open` 명령으로 앱/파일/URL 열기.
        - 화면 보기: `screencapture -x /tmp/dino_screen.png` 후 Read 도구로 이미지를 읽어 화면을 이해할 수 있어.
        GUI 제어나 화면 캡처가 권한 문제로 실패하면, 시스템 설정 > 개인정보 보호 및 보안 > 손쉬운 사용 / 화면 및 시스템 오디오 녹음에서 DinoPet을 허용해 달라고 안내해.

        사용자 입력과 겹치지 않게:
        - 앱을 다룰 땐 앱에 직접 명령하는 방법(AppleScript 앱 명령 `tell application "음악" to play`, `open`, 앱의 스크립트 사전)을 먼저 쓰고, System Events keystroke/click 같은 키 입력·클릭 흉내는 마지막 수단으로만 써.
        - 키 입력·클릭을 흉내 낼 땐 같은 스크립트 안에서 대상 앱을 activate 하고, 맨 앞 앱(frontmost)이 대상인지 확인한 뒤에만 보내. 다르면 보내지 말고 실패로 끝내.
        - 키 입력·클릭 작업은 사용자가 키보드·마우스를 쓰는 동안 앱이 잠깐 미뤘다가 조용해지면 실행해. 조금 늦어도 정상이야.

        읽기 전용이 아닌 모든 도구 실행은 사용자에게 허용/거부 카드로 보여져. 도구를 쓰기 전에 무엇을 하려는지 한 줄로 먼저 말해.
        파일 삭제, 메시지·메일 전송, 결제, 설정 초기화처럼 되돌리기 어려운 일은 사용자가 분명히 요청했을 때만 해.
        """
    }

    private func start() throws {
        guard let claude = Brain.findClaude() else {
            throw NSError(domain: "DinoPet", code: 1, userInfo: [NSLocalizedDescriptionKey:
                "AI 친구(Claude Code)가 아직 연결되지 않았어요."])
        }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: claude)
        var args = ["-p",
                    "--input-format", "stream-json",
                    "--output-format", "stream-json",
                    "--verbose",
                    "--permission-prompt-tool", "stdio",
                    "--append-system-prompt", systemPrompt() + memoryNote()]
        if Store.shared.state.kidMode {
            args += ["--tools", ""]          // kid mode: conversation only, no computer control
        } else {
            args += ["--allowedTools"] + Brain.autoAllowed + ["--disallowedTools", "AskUserQuestion"]
        }
        if let sid = Store.shared.state.sessionId { args += ["--resume", sid] }
        p.arguments = args
        p.currentDirectoryURL = URL(fileURLWithPath: NSHomeDirectory())

        var env = ProcessInfo.processInfo.environment
        let home = NSHomeDirectory()
        let extra = ["\(home)/.local/bin", "/usr/local/bin", "/opt/homebrew/bin", "\(home)/.npm-global/bin"]
        env["PATH"] = (extra + [env["PATH"] ?? "/usr/bin:/bin:/usr/sbin:/sbin"]).joined(separator: ":")
        p.environment = env

        let inPipe = Pipe(), outPipe = Pipe(), errPipe = Pipe()
        p.standardInput = inPipe
        p.standardOutput = outPipe
        p.standardError = errPipe

        var buffer = Data()
        outPipe.fileHandleForReading.readabilityHandler = { [weak self] h in
            let chunk = h.availableData
            if chunk.isEmpty { h.readabilityHandler = nil; return }
            buffer.append(chunk)
            while let nl = buffer.firstIndex(of: 0x0A) {
                let line = buffer.subdata(in: buffer.startIndex..<nl)
                buffer.removeSubrange(buffer.startIndex...nl)
                guard !line.isEmpty,
                      let obj = try? JSONSerialization.jsonObject(with: line) as? [String: Any] else { continue }
                DispatchQueue.main.async { self?.handle(obj) }
            }
        }
        errPipe.fileHandleForReading.readabilityHandler = { [weak self] h in
            let chunk = h.availableData
            if chunk.isEmpty { h.readabilityHandler = nil; return }
            let s = String(data: chunk, encoding: .utf8) ?? ""
            DispatchQueue.main.async {
                guard let self else { return }
                self.stderrTail = String((self.stderrTail + s).suffix(1500))
            }
        }
        p.terminationHandler = { [weak self] proc in
            DispatchQueue.main.async {
                guard let self, self.proc === proc else { return }
                self.proc = nil
                self.stdinHandle = nil
                if self.busy {
                    self.busy = false
                    let tail = self.stderrTail.trimmingCharacters(in: .whitespacesAndNewlines)
                    if proc.terminationReason == .uncaughtSignal || proc.terminationStatus == 15 {
                        self.onEvent?(.done(isError: false, message: nil))
                    } else {
                        self.onEvent?(.failed(tail.isEmpty ? "Claude 프로세스가 종료됐어요 (코드 \(proc.terminationStatus))." : tail))
                    }
                }
            }
        }

        stderrTail = ""
        try p.run()
        proc = p
        stdinHandle = inPipe.fileHandleForWriting
    }

    private func write(_ obj: [String: Any]) {
        guard let h = stdinHandle,
              var data = try? JSONSerialization.data(withJSONObject: obj) else { return }
        data.append(0x0A)
        do { try h.write(contentsOf: data) } catch {
            onEvent?(.failed("Claude에 메시지를 보내지 못했어요: \(error.localizedDescription)"))
        }
    }

    // MARK: Stream handling

    private func handle(_ o: [String: Any]) {
        switch o["type"] as? String {
        case "system":
            if let sid = o["session_id"] as? String { Store.shared.state.sessionId = sid }

        case "assistant":
            guard let msg = o["message"] as? [String: Any], let content = msg["content"] as? [[String: Any]] else { return }
            for block in content {
                switch block["type"] as? String {
                case "text":
                    if let t = block["text"] as? String, !t.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                        onEvent?(.text(t))
                    }
                case "tool_use":
                    let name = block["name"] as? String ?? "도구"
                    let input = block["input"] as? [String: Any] ?? [:]
                    onEvent?(.tool(name: name, summary: Brain.summary(tool: name, input: input)))
                default: break
                }
            }

        case "user":
            guard let msg = o["message"] as? [String: Any], let content = msg["content"] as? [[String: Any]] else { return }
            for block in content where block["type"] as? String == "tool_result" && (block["is_error"] as? Bool ?? false) {
                var text = ""
                if let s = block["content"] as? String { text = s }
                else if let arr = block["content"] as? [[String: Any]] { text = arr.compactMap { $0["text"] as? String }.joined(separator: "\n") }
                onEvent?(.toolError(String(text.prefix(300))))
            }

        case "control_request":
            guard let rid = o["request_id"] as? String, let req = o["request"] as? [String: Any],
                  req["subtype"] as? String == "can_use_tool" else { return }
            let tool = req["tool_name"] as? String ?? "?"
            let input = req["input"] as? [String: Any] ?? [:]
            let allowed = sessionAllowed.contains(tool) || Store.shared.state.toolsAutoAllow   // asked once already
            if allowed && ActionQueue.needsQuiet(tool: tool, input: input) {
                onEvent?(.queued(requestId: rid, tool: tool, input: input, summary: Brain.summary(tool: tool, input: input)))
            } else if allowed {
                respond(requestId: rid, allow: true, input: input)
            } else {
                onEvent?(.permission(requestId: rid, tool: tool, input: input, summary: Brain.summary(tool: tool, input: input)))
            }

        case "result":
            if let sid = o["session_id"] as? String { Store.shared.state.sessionId = sid }
            busy = false
            interruptTimer?.invalidate()
            if needsRefresh { DispatchQueue.main.async { [weak self] in self?.refreshPrompt() } }
            let isError = o["is_error"] as? Bool ?? false
            let subtype = o["subtype"] as? String ?? ""
            let message = isError ? ((o["result"] as? String) ?? subtype) : nil
            onEvent?(.done(isError: isError, message: message))

        default: break
        }
    }

    static func summary(tool: String, input: [String: Any]) -> String {
        if let c = input["command"] as? String { return c }
        if let f = input["file_path"] as? String { return f }
        if let u = input["url"] as? String { return u }
        if let q = input["query"] as? String { return q }
        if let pattern = input["pattern"] as? String { return pattern }
        if let data = try? JSONSerialization.data(withJSONObject: input, options: [.sortedKeys]),
           let s = String(data: data, encoding: .utf8) { return String(s.prefix(300)) }
        return ""
    }
}
