import AppKit

/// Is the AI (Claude Code CLI) installed and signed in? Used for the first-run "connect your AI friend" flow.
enum AIStatus: Equatable { case missing, loggedOut, ok }

enum AIConnect {
    /// DINOPET_NO_AI=1 pretends Claude Code is not installed (for testing the first-run flow).
    static var disabled: Bool { ProcessInfo.processInfo.environment["DINOPET_NO_AI"] == "1" }

    static let installGuideURL = URL(string: "https://docs.claude.com/en/docs/claude-code/setup")!
    static let signupURL = URL(string: "https://claude.ai")!

    /// Interprets `claude auth status` (only the `loggedIn` field is read).
    static func classify(found: Bool, output: String, exitCode: Int32, hasAPIKey: Bool = false) -> AIStatus {
        guard found else { return .missing }
        if hasAPIKey { return .ok }
        if let a = output.firstIndex(of: "{"), let b = output.lastIndex(of: "}"), a < b,
           let o = try? JSONSerialization.jsonObject(with: Data(output[a...b].utf8)) as? [String: Any],
           let li = o["loggedIn"] as? Bool {
            return li ? .ok : .loggedOut
        }
        let l = output.lowercased()
        if l.contains("unknown command") || l.contains("unknown option") { return .ok }   // older CLI: errors are caught on the first chat
        return exitCode == 0 ? .ok : .loggedOut
    }

    /// Does an error from a chat turn mean "not signed in"?
    static func isAuthError(_ text: String) -> Bool {
        let l = text.lowercased()
        return ["not logged in", "please run /login", "log in", "login", "authenticat", "invalid api key", "api key",
                "unauthorized", "401", "oauth", "로그인"].contains { l.contains($0) }
    }

    /// Checks in the background; `completion` runs on the main queue.
    static func check(_ completion: @escaping (AIStatus) -> Void) {
        if Adapter.active != nil { completion(.ok); return }          // the user's own external AI
        DispatchQueue.global().async {
            let st: AIStatus
            if let claude = Brain.findClaude() {
                let (out, code) = run(claude, ["auth", "status"], timeout: 20)
                st = classify(found: true, output: out, exitCode: code,
                              hasAPIKey: !(ProcessInfo.processInfo.environment["ANTHROPIC_API_KEY"] ?? "").isEmpty)
            } else { st = .missing }
            DispatchQueue.main.async { completion(st) }
        }
    }

    /// Runs the official install script. `completion(ok, log tail)` on the main queue.
    static func install(_ completion: @escaping (Bool, String) -> Void) {
        DispatchQueue.global().async {
            let (out, code) = run("/bin/bash", ["-c", "curl -fsSL https://claude.ai/install.sh | bash"], timeout: 600)
            let tail = String(out.suffix(600))
            DispatchQueue.main.async { completion(code == 0 && Brain.findClaude() != nil, tail) }
        }
    }

    /// Opens a Terminal window that runs `claude auth login` (sign-in happens in the browser).
    static func openLogin() -> Bool {
        guard let claude = Brain.findClaude() else { return false }
        let f = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("DinoPet-login.command")
        let script = """
        #!/bin/zsh -l
        clear
        echo "🦖 DinoPet: Claude에 로그인해요. 브라우저가 열리면 로그인하고, 끝나면 이 창을 닫아 주세요."
        echo
        '\(claude.replacingOccurrences(of: "'", with: "'\\''"))' auth login

        """
        do {
            try script.write(to: f, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: f.path)
        } catch { return false }
        return NSWorkspace.shared.open(f)
    }

    private static func run(_ exe: String, _ args: [String], timeout: TimeInterval) -> (String, Int32) {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: exe)
        p.arguments = args
        var env = ProcessInfo.processInfo.environment
        let home = NSHomeDirectory()
        env["PATH"] = (["\(home)/.local/bin", "/usr/local/bin", "/opt/homebrew/bin"] + [env["PATH"] ?? "/usr/bin:/bin"]).joined(separator: ":")
        p.environment = env
        let out = Pipe()
        p.standardOutput = out; p.standardError = out; p.standardInput = FileHandle.nullDevice
        do { try p.run() } catch { return (error.localizedDescription, -1) }
        let killer = DispatchWorkItem { if p.isRunning { p.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: killer)
        let data = out.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        killer.cancel()
        return (String(data: data, encoding: .utf8) ?? "", p.terminationStatus)
    }
}
