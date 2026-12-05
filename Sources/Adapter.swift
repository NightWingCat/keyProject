import Foundation
import CryptoKit

/// External-AI adapter (spec v1). Claude Code stays the default AI. A user who uses another AI pastes our prompt
/// into that AI; it writes `<state>/adapter/adapter.json` (+ an optional wrapper script) that runs its own CLI.
/// The app asks once per file content (hash) before using it. Chat, personality tuning and drawing work through it;
/// computer control (tools) stays Claude-only. Replies are only ever treated as conversation text.
struct AdapterConfig: Equatable {
    var name: String
    var command: String
    var args: [String]
    var supportsImages: Bool
}

enum Adapter {
    static let timeout: TimeInterval = 120
    static var dir: URL { Store.shared.dir.appendingPathComponent("adapter", isDirectory: true) }
    static var file: URL { dir.appendingPathComponent("adapter.json") }

    static func hash(_ d: Data) -> String { SHA256.hash(data: d).map { String(format: "%02x", $0) }.joined() }

    /// Spec check. Returns the config, or a reason the user's AI can act on.
    static func parse(_ data: Data) -> (AdapterConfig?, String?) {
        guard let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return (nil, "adapter.json이 올바른 JSON 객체가 아니에요.")
        }
        guard let name = (o["name"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty else {
            return (nil, "\"name\"(문자열)이 필요해요.")
        }
        guard let command = (o["command"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !command.isEmpty else {
            return (nil, "\"command\"(실행 파일 경로나 이름)가 필요해요.")
        }
        var args: [String] = []
        if let a = o["args"] {
            guard let arr = a as? [Any], arr.allSatisfy({ $0 is String }) else { return (nil, "\"args\"는 문자열 배열이어야 해요.") }
            args = arr as! [String]
        }
        if let s = o["supportsImages"], (s as? NSNumber).map({ CFGetTypeID($0) == CFBooleanGetTypeID() }) != true {
            return (nil, "\"supportsImages\"는 true/false여야 해요.")
        }
        let lowered = (String(data: data, encoding: .utf8) ?? "").lowercased()
        if ["api_key", "apikey", "\"sk-", "secret", "password", "token\""].contains(where: { lowered.contains($0) }) {
            return (nil, "adapter.json에 API 키나 비밀값을 넣으면 안 돼요. AI CLI가 이미 가진 로그인/설정을 써 주세요.")
        }
        return (AdapterConfig(name: String(name.prefix(40)), command: command, args: args,
                              supportsImages: o["supportsImages"] as? Bool ?? false), nil)
    }

    /// The file on disk right now (config or error, plus its hash). nil when there is no adapter.json.
    static func current() -> (config: AdapterConfig?, error: String?, hash: String)? {
        guard let d = try? Data(contentsOf: file), d.count < 64 * 1024 else { return nil }
        let (c, e) = parse(d)
        return (c, e, hash(d))
    }

    /// The adapter in use: only when the user approved exactly this file content.
    static var active: AdapterConfig? {
        activeConfig(data: try? Data(contentsOf: file), approved: Store.shared.state.adapterHash)
    }

    /// Any change to the file (even one byte) means the user must approve it again.
    static func activeConfig(data: Data?, approved: String?) -> AdapterConfig? {
        guard let data, let approved, hash(data) == approved else { return nil }
        return parse(data).0
    }

    /// stdout → reply. Either JSONL ({"type":"text"|"done"|"error"}) or plain text.
    static func parseOutput(_ s: String) -> (text: String?, error: String?) {
        let lines = s.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        func obj(_ l: String) -> [String: Any]? {
            guard l.hasPrefix("{"), let o = try? JSONSerialization.jsonObject(with: Data(l.utf8)) as? [String: Any],
                  o["type"] is String else { return nil }
            return o
        }
        if let first = lines.first, obj(first) != nil {
            var text = ""
            for l in lines {
                guard let o = obj(l) else { text += l + "\n"; continue }
                switch o["type"] as? String {
                case "text": text += o["text"] as? String ?? ""
                case "error": return (nil, (o["message"] as? String).map { String($0.prefix(500)) } ?? "어댑터가 오류를 알렸어요.")
                default: break
                }
            }
            let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
            return t.isEmpty ? (nil, "어댑터 응답에 글이 없었어요.") : (t, nil)
        }
        let t = s.trimmingCharacters(in: .whitespacesAndNewlines)
        return t.isEmpty ? (nil, "어댑터 응답이 비어 있었어요.") : (t, nil)
    }

    static func request(system: String, messages: [[String: String]], images: [String] = [], wantJson: Bool) -> [String: Any] {
        var r: [String: Any] = ["v": 1, "system": system, "messages": messages, "wantJson": wantJson]
        if !images.isEmpty { r["images"] = images }
        return r
    }

    /// Runs the adapter once (blocking; call off the main thread). `started` gets the process so it can be stopped.
    static func runSync(_ c: AdapterConfig, request: [String: Any], timeout: TimeInterval = Adapter.timeout,
                        started: ((Process) -> Void)? = nil) -> (reply: String?, error: String?, stderr: String) {
        let p = Process()
        if c.command.contains("/") { p.executableURL = URL(fileURLWithPath: (c.command as NSString).expandingTildeInPath); p.arguments = c.args }
        else { p.executableURL = URL(fileURLWithPath: "/usr/bin/env"); p.arguments = [c.command] + c.args }
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        p.currentDirectoryURL = dir
        var env = ProcessInfo.processInfo.environment
        let home = NSHomeDirectory()
        env["PATH"] = (["\(home)/.local/bin", "/usr/local/bin", "/opt/homebrew/bin", "\(home)/.npm-global/bin"]
                       + [env["PATH"] ?? "/usr/bin:/bin"]).joined(separator: ":")
        p.environment = env
        let inPipe = Pipe(), outPipe = Pipe(), errPipe = Pipe()
        p.standardInput = inPipe; p.standardOutput = outPipe; p.standardError = errPipe
        do { try p.run() } catch { return (nil, "어댑터를 실행하지 못했어요: \(error.localizedDescription)", "") }
        started?(p)
        var timedOut = false
        let killer = DispatchWorkItem { if p.isRunning { timedOut = true; p.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: killer)
        DispatchQueue.global().async {
            if let d = try? JSONSerialization.data(withJSONObject: request) { try? inPipe.fileHandleForWriting.write(contentsOf: d) }
            try? inPipe.fileHandleForWriting.close()
        }
        var errData = Data()
        let errDone = DispatchSemaphore(value: 0)
        DispatchQueue.global().async { errData = errPipe.fileHandleForReading.readDataToEndOfFile(); errDone.signal() }
        let out = outPipe.fileHandleForReading.readDataToEndOfFile()
        errDone.wait()
        p.waitUntilExit()
        killer.cancel()
        let errText = String(String(data: errData, encoding: .utf8)?.suffix(1500) ?? "")
        if timedOut { return (nil, "어댑터가 \(Int(timeout))초 안에 대답하지 않았어요.", errText) }
        if p.terminationReason == .uncaughtSignal { return (nil, "멈췄어요.", errText) }
        let (text, err) = parseOutput(String(data: out, encoding: .utf8) ?? "")
        if let err { return (nil, err, errText) }
        if p.terminationStatus != 0 { return (nil, "어댑터가 오류로 끝났어요 (종료 코드 \(p.terminationStatus)).", errText) }
        return (text, nil, errText)
    }

    /// Async wrapper; `done` runs on the main queue.
    static func run(_ c: AdapterConfig, request: [String: Any], timeout: TimeInterval = Adapter.timeout,
                    started: ((Process) -> Void)? = nil, done: @escaping (String?, String?, String) -> Void) {
        DispatchQueue.global().async {
            let r = runSync(c, request: request, timeout: timeout, started: started)
            DispatchQueue.main.async { done(r.reply, r.error, r.stderr) }
        }
    }

    static let pingRequest = request(system: "너는 데스크톱 펫 공룡 DinoPet의 대화 상대야.",
                                     messages: [["role": "user", "content": "안녕! 한 문장으로 인사해 줘"]], wantJson: false)

    /// Claude-style content blocks → (text, base64 PNG/JPEG images).
    static func split(_ content: [[String: Any]]) -> (String, [String]) {
        var text: [String] = [], images: [String] = []
        for b in content {
            if b["type"] as? String == "text", let t = b["text"] as? String { text.append(t) }
            if b["type"] as? String == "image", let d = (b["source"] as? [String: Any])?["data"] as? String { images.append(d) }
        }
        return (text.joined(separator: "\n"), images)
    }

    // MARK: The prompt the user pastes into their other AI

    /// `customState`: DinoPet runs on a non-default state folder (tests, portable copies) → the check command names it.
    static func prompt(exe: String, stateDir: String, adapterDir: String, windows: Bool = false, customState: Bool = false) -> String {
        let check = windows ? "\"\(exe)\" --check-adapter" + (customState ? " \"\(stateDir)\"" : "")
                            : "'\(exe)' --check-adapter" + (customState ? " '\(stateDir)'" : "")
        return """
        너는 이 컴퓨터에서 쓰이는 AI야. 데스크톱 펫 앱 DinoPet이 너를 대화 상대로 쓰려고 해.
        아래 규격에 맞춰 너 자신의 CLI(비대화형 모드)를 감싸는 어댑터를 만들고, 확인 명령을 실행해서 결과(OK/오류)를 사용자에게 알려 줘.

        - DinoPet 실행 파일: \(exe)
        - DinoPet 상태 폴더: \(stateDir)
        - 어댑터 폴더(여기에 만들어 줘): \(adapterDir)

        [DinoPet 외부 AI 어댑터 규격 v1]
        1. 어댑터 폴더에 adapter.json을 만들어:
           {"name": "표시 이름(예: Gemini CLI)", "command": "실행 파일(절대 경로 권장)", "args": ["인자", "..."], "supportsImages": false}
           - 필요하면 같은 폴더에 변환 스크립트(예: adapter.py\(windows ? ", adapter.ps1" : ", adapter.sh"))를 두고 command/args로 그걸 실행해도 돼.\(windows ? "\n   - Windows에서 .ps1/.cmd는 command를 \"powershell.exe\"(args: [\"-NoProfile\",\"-ExecutionPolicy\",\"Bypass\",\"-File\",\"스크립트 경로\"])나 \"cmd.exe\"(args: [\"/c\",\"스크립트 경로\"])로 지정해." : "\n   - 스크립트는 실행 권한(chmod +x)을 주거나 command를 /usr/bin/python3 같은 인터프리터로 지정해.")
           - 작업 폴더는 어댑터 폴더야. 창 없이 실행되고, 키보드 입력은 받을 수 없어.
        2. DinoPet은 대화 한 턴마다 command를 새로 실행하고, stdin으로 JSON 하나를 보낸 뒤 stdin을 닫아:
           {"v":1, "system":"시스템 지시", "messages":[{"role":"user"|"assistant", "content":"..."}], "images":["base64 PNG", ...](supportsImages일 때만, 없을 수 있음), "wantJson": true|false}
           - messages는 지금까지의 대화(마지막이 이번 사용자 말)야. system은 시스템 프롬프트로 써 줘.
           - wantJson이 true면 대답을 JSON 객체 하나로만 해야 해(설명·코드 블록 없이).
        3. 대답은 stdout으로 둘 중 하나의 형식으로 해:
           (a) 평문: 대답 글 그대로
           (b) JSONL: 한 줄에 하나씩 {"type":"text","text":"..."} … 마지막에 {"type":"done"}
               실패하면 {"type":"error","message":"사용자에게 보일 이유"}
        4. 정상이면 종료 코드 0, 120초 안에 끝나야 해. stderr는 로그로만 쓰여.
        5. API 키 같은 비밀값은 adapter.json이나 스크립트에 절대 쓰지 마. 네 CLI가 이미 가진 로그인/설정을 써.
        6. 도구 실행·파일 수정·명령 실행은 하지 말고 글로만 대답하게 설정해(가능하면 CLI의 도구를 끄는 옵션을 써).

        예시 입력(stdin): {"v":1,"system":"너는 다정한 공룡 친구야.","messages":[{"role":"user","content":"안녕!"}],"wantJson":false}
        예시 출력(stdout, JSONL): {"type":"text","text":"안녕! 반가워 🦖"}
                                  {"type":"done"}

        다 만들었으면 이 명령으로 확인해: \(check)
        - "OK"가 나오면 사용자에게 "DinoPet 화면에서 [연결]을 눌러 주세요"라고 알려 줘.
        - 오류가 나오면 이유를 보고 어댑터를 고친 뒤 다시 확인해.
        """
    }

    // MARK: CLI helpers

    /// `--mock-adapter [jsonl|plain|error|sleep]`: a fake external AI for tests. Echoes the last user message.
    static func mockMain(_ mode: String) -> Never {
        let input = FileHandle.standardInput.readDataToEndOfFile()
        let o = (try? JSONSerialization.jsonObject(with: input) as? [String: Any]) ?? [:]
        let last = ((o["messages"] as? [[String: Any]])?.last?["content"] as? String) ?? ""
        let reply = (o["wantJson"] as? Bool == true) ? #"{"note":"mock"}"# : "(가짜 AI) \(last.prefix(200))"
        switch mode {
        case "plain": print(reply)
        case "error": print(#"{"type":"error","message":"가짜 AI 오류"}"#)
        case "sleep": Thread.sleep(forTimeInterval: 30); print(reply)
        default:
            if let d = try? JSONSerialization.data(withJSONObject: ["type": "text", "text": reply]) { print(String(decoding: d, as: UTF8.self)) }
            print(#"{"type":"done"}"#)
        }
        exit(0)
    }

    /// `--check-adapter`: spec check + ping, printed so the user's AI can fix things itself.
    static func checkMain() -> Never {
        print("어댑터 파일: \(file.path)")
        guard let cur = current() else { print("오류: adapter.json이 없어요."); exit(1) }
        guard let c = cur.config else { print("오류: \(cur.error ?? "규격에 맞지 않아요.")"); exit(1) }
        print("이름: \(c.name) · 명령: \(([c.command] + c.args).joined(separator: " ")) · 그림 입력: \(c.supportsImages ? "예" : "아니요")")
        let r = runSync(c, request: pingRequest)
        if let reply = r.reply {
            print("응답: \(reply.prefix(200))")
            print(Store.shared.state.adapterHash == cur.hash ? "OK (이미 연결돼 있어요)" : "OK — DinoPet 화면에서 [연결]을 눌러 주세요.")
            exit(0)
        }
        print("오류: \(r.error ?? "알 수 없는 오류")")
        if !r.stderr.isEmpty { print("stderr:\n\(r.stderr)") }
        exit(1)
    }
}
