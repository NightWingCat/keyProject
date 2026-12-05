import AppKit
import CryptoKit

/// Auto-update from GitHub Releases (public repo, no login needed).
/// Release assets: DinoPet-mac.zip, DinoPet-win-x64.exe, SHA256SUMS. The state file is never touched.
enum Updater {
    static let repo = "NightWingCat/keyProject"
    static let macAsset = "DinoPet-mac.zip"

    struct Release: Equatable { let version: String; let notes: String; let assets: [String: URL] }
    enum Failure: Error { case network(String), notFound, noReleases, noAsset, badChecksum, badBundle, swap(String) }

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

    private static func get(_ url: URL, _ done: @escaping (Data?, Int, String?) -> Void) {
        var r = URLRequest(url: url, timeoutInterval: 60)
        r.setValue("DinoPet-updater", forHTTPHeaderField: "User-Agent")
        if url.host == "api.github.com" { r.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept") }
        URLSession.shared.dataTask(with: r) { data, resp, err in
            let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
            DispatchQueue.main.async { done(data, code, err?.localizedDescription) }
        }.resume()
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
            guard code == 200, let data, let rel = parseRelease(data) else { done(.failure(.network(err ?? "HTTP \(code)"))); return }
            done(.success(compare(rel.version, current) > 0 ? rel : nil))
        }
    }

    /// Downloads, verifies SHA256, unpacks and checks the new app, then swaps it in and relaunches.
    static func install(_ rel: Release, _ done: @escaping (Failure?) -> Void) {
        guard let zipURL = rel.assets[macAsset], let sumsURL = rel.assets["SHA256SUMS"] else { done(.noAsset); return }
        get(sumsURL) { sumsData, c1, e1 in
            guard c1 == 200, let sumsData else { done(.network(e1 ?? "HTTP \(c1)")); return }
            let sums = parseSums(String(decoding: sumsData, as: UTF8.self))
            get(zipURL) { zip, c2, e2 in
                guard c2 == 200, let zip else { done(.network(e2 ?? "HTTP \(c2)")); return }
                guard verify(zip, name: macAsset, sums: sums) else { done(.badChecksum); return }
                do { try swapIn(zip: zip, version: rel.version) } catch let f as Failure { done(f); return } catch { done(.swap(error.localizedDescription)); return }
                done(nil)
                NSApp.terminate(nil)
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
        case .noAsset: return ("이번 버전에는 맥용 파일이 없어요.", "Release에 \(macAsset)와 SHA256SUMS가 있어야 해요.")
        case .badChecksum: return ("받은 파일이 이상해서 설치하지 않았어. 안전이 먼저야!", "SHA256이 SHA256SUMS와 달라요.")
        case .badBundle: return ("받은 앱이 이상해서 설치하지 않았어.", "앱 식별자나 버전이 Release와 맞지 않아요.")
        case .swap(let e): return ("바꿔 끼우다가 문제가 생겼어. 지금 버전은 그대로야.", e)
        }
    }
}
