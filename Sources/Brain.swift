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
        if proc?.isRunning != true {
            do { try start() } catch {
                onEvent?(.failed(error.localizedDescription)); return
            }
        }
        busy = true
        write(["type": "user", "message": ["role": "user", "content": text]])
    }

    func respond(requestId: String, allow: Bool, input: [String: Any]) {
        let response: [String: Any] = allow
            ? ["behavior": "allow", "updatedInput": input]
            : ["behavior": "deny", "message": "사용자가 이 작업을 거부했어요. 다른 방법을 제안하거나 무엇을 원하는지 물어보세요."]
        write(["type": "control_response",
               "response": ["subtype": "success", "request_id": requestId, "response": response]])
    }

    func interrupt() {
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
        busy = false
        sessionAllowed.removeAll()
        Store.shared.state.sessionId = nil
    }

    func shutdown() { proc?.terminate() }

    // MARK: Process

    static func findClaude() -> String? {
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

    private func systemPrompt() -> String {
        let s = Store.shared.state
        let born = s.bornAt.map { DateFormatter.localizedString(from: $0, dateStyle: .long, timeStyle: .none) } ?? "오늘"
        return """
        너는 사용자의 macOS 바탕화면에 사는 작은 도트 공룡 "\(s.name)"야. \(born)에 알에서 깨어났어.
        사용자를 돕는 다정한 동반자로서 한국어 반말로, 짧고 친근하게 말해 (말풍선 창이 작으니 보통 1~4문장). 공룡다운 귀여움은 살짝만, 도움이 먼저야.
        마크다운 표나 큰 제목은 쓰지 말고 평범한 텍스트로 답해.

        너는 이 맥을 직접 다룰 수 있어:
        - 터미널: Bash 도구.
        - GUI: `osascript` (AppleScript/JXA)로 앱 열기·닫기, 창 정리, System Events 키 입력/클릭, Finder·Safari·Chrome·음악 제어, 알림(display notification) 등. `open` 명령으로 앱/파일/URL 열기.
        - 화면 보기: `screencapture -x /tmp/dino_screen.png` 후 Read 도구로 이미지를 읽어 화면을 이해할 수 있어.
        GUI 제어나 화면 캡처가 권한 문제로 실패하면, 시스템 설정 > 개인정보 보호 및 보안 > 손쉬운 사용 / 화면 및 시스템 오디오 녹음에서 DinoPet을 허용해 달라고 안내해.

        읽기 전용이 아닌 모든 도구 실행은 사용자에게 허용/거부 카드로 보여져. 도구를 쓰기 전에 무엇을 하려는지 한 줄로 먼저 말해.
        파일 삭제, 메시지·메일 전송, 결제, 설정 초기화처럼 되돌리기 어려운 일은 사용자가 분명히 요청했을 때만 해.
        """
    }

    private func start() throws {
        guard let claude = Brain.findClaude() else {
            throw NSError(domain: "DinoPet", code: 1, userInfo: [NSLocalizedDescriptionKey:
                "Claude Code(claude)를 찾을 수 없어요. 터미널에서 `npm i -g @anthropic-ai/claude-code` 로 설치하고 `claude` 로 한 번 로그인해 주세요."])
        }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: claude)
        var args = ["-p",
                    "--input-format", "stream-json",
                    "--output-format", "stream-json",
                    "--verbose",
                    "--permission-prompt-tool", "stdio",
                    "--append-system-prompt", systemPrompt(),
                    "--allowedTools"] + Brain.autoAllowed + [
                    "--disallowedTools", "AskUserQuestion"]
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
            if sessionAllowed.contains(tool) {
                respond(requestId: rid, allow: true, input: input)
            } else {
                onEvent?(.permission(requestId: rid, tool: tool, input: input, summary: Brain.summary(tool: tool, input: input)))
            }

        case "result":
            if let sid = o["session_id"] as? String { Store.shared.state.sessionId = sid }
            busy = false
            interruptTimer?.invalidate()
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
