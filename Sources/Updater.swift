import AppKit
import CryptoKit

/// Auto-update from GitHub Releases (public repo, no login needed).
/// Release assets: DinoPet-mac.zip, DinoPet-win-x64.exe, SHA256SUMS. The state file is never touched.
enum Updater {
    static let repo = "NightWingCat/keyProject"
    static let macAsset = "DinoPet-mac.zip"

    struct Release: Equatable { let version: String; let notes: String; let assets: [String: URL] }
    enum Failure: Error { case network(String), rateLimited(String), notFound, noReleases, noAsset, badChecksum, badBundle, swap(String) }

    static var current: String { Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0.0.0" }

    /// "v1.2.10" > "1.2.9"; missing parts count as 0; pre-release suffixes are ignored.
    static func compare(_ a: String, _ b: String) -> Int {
        func parts(_ s: String) -> [Int] {
            let core = s.trimmingCharacters(in: .whitespaces).drop(while: { $0 == "v" || $0 == "V" })
                .split(whereSeparator: { $0 == "-" || $0 == "+" }).first.map(String.init) ?? ""
            return core.split(separator: ".").map { Int($0.prefix(while: \.isNumber)) ?? 0 }
        }
        let x = parts(a), y = parts(b)
        for i in 0..<max(x.count, y.count) {
            let p = i < x.count ? x[i] : 0, q = i < y.count ? y[i] : 0
            if p != q { return p < q ? -1 : 1 }
        }
        return 0
    }

    static func parseRelease(_ data: Data) -> Release? {
        guard let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let tag = o["tag_name"] as? String, !(o["draft"] as? Bool ?? false), !(o["prerelease"] as? Bool ?? false) else { return nil }
        var assets: [String: URL] = [:]
        for a in o["assets"] as? [[String: Any]] ?? [] {
            if let n = a["name"] as? String, let s = a["browser_download_url"] as? String, let u = URL(string: s) { assets[n] = u }
        }
        return Release(version: tag, notes: String((o["body"] as? String ?? "").prefix(400)), assets: assets)
    }

    /// `sha256sum` format: "<hex>  <name>" per line.
    static func parseSums(_ text: String) -> [String: String] {
        var out: [String: String] = [:]
        for line in text.split(whereSeparator: \.isNewline) {
            let f = line.split(separator: " ", omittingEmptySubsequences: true)
            guard f.count >= 2, f[0].count == 64 else { continue }
            out[String(f.last!).trimmingCharacters(in: CharacterSet(charactersIn: "*"))] = f[0].lowercased()
        }
        return out
    }

    static func sha256(_ data: Data) -> String { SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined() }
    static func verify(_ data: Data, name: String, sums: [String: String]) -> Bool {
        guard let want = sums[name] else { return false }
        return sha256(data) == want
    }

    /// Running from a git checkout (e.g. pulled with Fork)? Then updates come from git, not from here.
    static func isGitCheckout(_ url: URL = Bundle.main.bundleURL) -> Bool {
        var d = url.deletingLastPathComponent()
        while d.path != "/" {
            if FileManager.default.fileExists(atPath: d.appendingPathComponent(".git").path) { return true }
            d = d.deletingLastPathComponent()
        }
        return false
    }

    /// GitHub answers 403/429 when too many requests came from this network: not a connection problem.
    static func httpFailure(_ code: Int, _ err: String?) -> Failure {
        code == 403 || code == 429 ? .rateLimited("HTTP \(code) (요청 한도 초과)") : .network(err ?? "HTTP \(code)")
    }

    /// The update steps shown in the progress window, and how much of the whole bar each one fills.
    enum Step: Int, CaseIterable {
        case download = 1, verify, swap, restart
        var title: String {
            switch self {
            case .download: return "새 버전 내려받는 중"
            case .verify: return "안전한 파일인지 확인하는 중 (SHA256)"
            case .swap: return "새 버전으로 바꾸는 중"
            case .restart: return "다시 켜는 중"
            }
        }
        /// Overall 0…1 for this step at `fraction` 0…1 (download is the long one: 0–80%).
        func overall(_ fraction: Double) -> Double {
            let f = min(max(fraction, 0), 1)
            switch self {
            case .download: return 0.8 * f
            case .verify: return 0.8 + 0.05 * f
            case .swap: return 0.85 + 0.1 * f
            case .restart: return 0.95 + 0.05 * f
            }
        }
    }

    private static var observations: [NSKeyValueObservation] = []

    private static func get(_ url: URL, progress: ((Double) -> Void)? = nil, _ done: @escaping (Data?, Int, String?) -> Void) {
        var r = URLRequest(url: url, timeoutInterval: 60)
        r.setValue("DinoPet-updater", forHTTPHeaderField: "User-Agent")
        if url.host == "api.github.com" { r.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept") }
        var obs: NSKeyValueObservation?
        let task = URLSession.shared.dataTask(with: r) { data, resp, err in
            let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
            DispatchQueue.main.async {
                if let obs { obs.invalidate(); observations.removeAll { $0 === obs } }
                done(data, code, err?.localizedDescription)
            }
        }
        if let progress {
            obs = task.progress.observe(\.fractionCompleted) { p, _ in
                let f = p.fractionCompleted
                DispatchQueue.main.async { progress(f) }
            }
            observations.append(obs!)
        }
        task.resume()
    }

    /// Latest release, or nil when none is newer. Errors only for real failures.
    static func check(_ done: @escaping (Result<Release?, Failure>) -> Void) {
        get(URL(string: "https://api.github.com/repos/\(repo)/releases/latest")!) { data, code, err in
            if code == 404 {
                // no published release yet (the repo itself answers) vs. a wrong/missing repo
                get(URL(string: "https://api.github.com/repos/\(repo)")!) { _, rc, rerr in
                    done(.failure(rc == 200 ? .noReleases : rc == 404 ? .notFound : .network(rerr ?? "HTTP \(rc)")))
                }
                return
            }
            guard code == 200, let data, let rel = parseRelease(data) else { done(.failure(httpFailure(code, err))); return }
            done(.success(compare(rel.version, current) > 0 ? rel : nil))
        }
    }

    /// Downloads, verifies SHA256, unpacks and checks the new app, then swaps it in and relaunches.
    /// `progress(step, 0…1 within the step)` drives the progress window.
    static func install(_ rel: Release, progress: @escaping (Step, Double) -> Void = { _, _ in }, _ done: @escaping (Failure?) -> Void) {
        guard let zipURL = rel.assets[macAsset], let sumsURL = rel.assets["SHA256SUMS"] else { done(.noAsset); return }
        progress(.download, 0)
        get(sumsURL) { sumsData, c1, e1 in
            guard c1 == 200, let sumsData else { done(httpFailure(c1, e1)); return }
            let sums = parseSums(String(decoding: sumsData, as: UTF8.self))
            get(zipURL, progress: { progress(.download, $0) }) { zip, c2, e2 in
                guard c2 == 200, let zip else { done(httpFailure(c2, e2)); return }
                progress(.download, 1)
                progress(.verify, 0)
                guard verify(zip, name: macAsset, sums: sums) else { done(.badChecksum); return }
                progress(.verify, 1)
                progress(.swap, 0)
                do { try swapIn(zip: zip, version: rel.version) } catch let f as Failure { done(f); return } catch { done(.swap(error.localizedDescription)); return }
                progress(.swap, 1)
                progress(.restart, 0.5)
                done(nil)
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) { NSApp.terminate(nil) }   // let the bar show it
            }
        }
    }

    private static func swapIn(zip: Data, version: String) throws {
        let fm = FileManager.default
        let work = fm.temporaryDirectory.appendingPathComponent("DinoPet-update-\(UUID().uuidString)")
        try fm.createDirectory(at: work, withIntermediateDirectories: true)
        let zipFile = work.appendingPathComponent(macAsset)
        try zip.write(to: zipFile)
        let unzip = Process()
        unzip.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        unzip.arguments = ["-x", "-k", zipFile.path, work.path]
        try unzip.run(); unzip.waitUntilExit()
        let newApp = work.appendingPathComponent("DinoPet.app")
        guard unzip.terminationStatus == 0, let b = Bundle(url: newApp),
              b.bundleIdentifier == Bundle.main.bundleIdentifier,
              let v = b.infoDictionary?["CFBundleShortVersionString"] as? String, compare(v, version) == 0 else { throw Failure.badBundle }
        let target = Bundle.main.bundleURL
        let old = target.deletingLastPathComponent().appendingPathComponent("DinoPet.old.app")
        // After this process exits: move the current app aside, put the new one in place, relaunch.
        // If the new one cannot be moved in, the old one is restored.
        let q = { (u: URL) in "'" + u.path.replacingOccurrences(of: "'", with: "'\\''") + "'" }
        let script = """
        #!/bin/bash
        while kill -0 \(ProcessInfo.processInfo.processIdentifier) 2>/dev/null; do sleep 0.3; done
        rm -rf \(q(old))
        if mv \(q(target)) \(q(old)) && mv \(q(newApp)) \(q(target)); then
          xattr -dr com.apple.quarantine \(q(target)) 2>/dev/null
          open \(q(target))
        else
          [ -d \(q(old)) ] && [ ! -d \(q(target)) ] && mv \(q(old)) \(q(target))
          open \(q(target))
        fi
        rm -rf \(q(work))/DinoPet-mac.zip
        """
        let sh = work.appendingPathComponent("swap.sh")
        try script.write(to: sh, atomically: true, encoding: .utf8)
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/bash")
        p.arguments = [sh.path]
        try p.run()
    }

    /// Leftover from a successful update.
    static func cleanup() {
        let old = Bundle.main.bundleURL.deletingLastPathComponent().appendingPathComponent("DinoPet.old.app")
        try? FileManager.default.removeItem(at: old)
    }

    static func message(_ f: Failure) -> (String, String) {
        switch f {
        case .noReleases: return ("아직 공개된 업데이트가 없어요. 지금 버전이 최신이에요 🦖", "GitHub 저장소 \(repo)에 공개된 Release가 아직 없어요.")
        case .notFound: return ("업데이트 저장소를 찾지 못했어요.", "GitHub 저장소 \(repo)를 찾지 못했어요 (404).")
        case .network(let e): return ("인터넷 연결을 확인해 줘. 나중에 다시 해 볼게!", e)
        case .rateLimited(let e): return ("GitHub이 잠깐 바빠요. 잠시 후 다시 시도해 줘! 🦖", e + " — 조금 기다렸다가 다시 '업데이트 확인'을 눌러 주세요.")
        case .noAsset: return ("이번 버전에는 맥용 파일이 없어요.", "Release에 \(macAsset)와 SHA256SUMS가 있어야 해요.")
        case .badChecksum: return ("받은 파일이 이상해서 설치하지 않았어. 안전이 먼저야!", "SHA256이 SHA256SUMS와 달라요.")
        case .badBundle: return ("받은 앱이 이상해서 설치하지 않았어.", "앱 식별자나 버전이 Release와 맞지 않아요.")
        case .swap(let e): return ("바꿔 끼우다가 문제가 생겼어. 지금 버전은 그대로야.", e)
        }
    }
}

/// Small window that shows the update steps with a progress bar (download → SHA256 → swap → restart).
final class UpdateProgressWindow {
    private let panel: NSPanel
    private let stepLabel = NSTextField(labelWithString: "")
    private let pctLabel = NSTextField(labelWithString: "0%")
    private let bar = NSProgressIndicator()
    private let list = NSTextField(labelWithString: "")

    init(version: String) {
        panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 380, height: 190), styleMask: [.titled], backing: .buffered, defer: false)
        panel.title = "DinoPet 업데이트 — \(version)"
        panel.level = .floating
        panel.isReleasedWhenClosed = false
        let v = panel.contentView!
        stepLabel.frame = NSRect(x: 20, y: 150, width: 280, height: 20)
        stepLabel.font = .boldSystemFont(ofSize: 13)
        pctLabel.frame = NSRect(x: 300, y: 150, width: 60, height: 20)
        pctLabel.alignment = .right
        pctLabel.font = .monospacedDigitSystemFont(ofSize: 13, weight: .semibold)
        bar.frame = NSRect(x: 20, y: 124, width: 340, height: 20)
        bar.style = .bar; bar.isIndeterminate = false; bar.minValue = 0; bar.maxValue = 100
        list.frame = NSRect(x: 20, y: 14, width: 340, height: 100)
        list.font = .systemFont(ofSize: 12)
        list.textColor = .secondaryLabelColor
        list.maximumNumberOfLines = 5
        [stepLabel, pctLabel, bar, list].forEach { v.addSubview($0) }
        update(.download, 0)
        panel.center()
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
    }

    static func listText(_ step: Updater.Step) -> String {
        Updater.Step.allCases.map { s in
            (s.rawValue < step.rawValue ? "✅ " : s == step ? "▶︎ " : "○ ") + "\(s.rawValue). " + s.title
        }.joined(separator: "\n")
    }

    func update(_ step: Updater.Step, _ fraction: Double) {
        let pct = Int((step.overall(fraction) * 100).rounded())
        bar.doubleValue = Double(pct)
        pctLabel.stringValue = "\(pct)%"
        stepLabel.stringValue = "\(step.rawValue)/4 · " + step.title + (step == .download ? "…" : "")
        list.stringValue = UpdateProgressWindow.listText(step)
    }

    func close() { panel.orderOut(nil) }
}
