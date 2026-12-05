import Foundation

/// The conversation kept on disk (<state>/chatlog.json), so the dino remembers after a restart
/// with whichever AI is connected: Claude gets the recent turns in its prompt (and can Read the file
/// for older ones), an external AI gets them as earlier messages. Never sent anywhere else.
struct ChatEntry: Codable, Equatable {
    let r: String        // "user" or "dino"
    let t: String
    let at: Date
}

enum ChatLog {
    static let maxEntries = 300
    static let maxChars = 4000
    private static var cache: [ChatEntry]?
    private static var cachePath: String?

    static var file: URL { Store.shared.dir.appendingPathComponent("chatlog.json") }

    static func all() -> [ChatEntry] {
        if let cache, cachePath == file.path { return cache }
        let list = (try? Data(contentsOf: file)).flatMap { try? JSONDecoder.iso.decode([ChatEntry].self, from: $0) } ?? []
        cache = list; cachePath = file.path
        return list
    }

    static func add(user: Bool, _ text: String) {
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !t.isEmpty else { return }
        var list = all()
        list.append(ChatEntry(r: user ? "user" : "dino", t: String(t.prefix(maxChars)), at: Date()))
        if list.count > maxEntries { list.removeFirst(list.count - maxEntries) }
        save(list)
    }

    static func clear() { save([]) }

    private static func save(_ list: [ChatEntry]) {
        cache = list; cachePath = file.path
        if let d = try? JSONEncoder.iso.encode(list) { try? d.write(to: file, options: .atomic) }
    }

    static func recent(_ n: Int) -> [ChatEntry] { Array(all().suffix(n)) }

    /// Earlier turns as adapter messages (oldest first).
    static func messages(_ entries: [ChatEntry]) -> [[String: String]] {
        entries.map { ["role": $0.r == "user" ? "user" : "assistant", "content": String($0.t.prefix(600))] }
    }

    /// Added to Claude's system prompt when it starts without a resumable session.
    static func memoryNote(_ entries: [ChatEntry], friend: String, filePath: String?) -> String {
        guard !entries.isEmpty else { return "" }
        let f = DateFormatter(); f.dateFormat = "M/d HH:mm"; f.locale = Locale(identifier: "ko_KR")
        var s = "\n\n[지난 대화 기억] 예전에 \(friend)와 나눈 대화 중 최근 부분이야(오래된 것부터). 자연스럽게 기억하고 이어 가. 그대로 다시 읊지는 마.\n"
        for e in entries {
            s += "- \(f.string(from: e.at)) \(e.r == "user" ? friend : "디노"): \(e.t.prefix(300).replacingOccurrences(of: "\n", with: " "))\n"
        }
        if let filePath { s += "더 오래된 대화 전체는 이 파일에 있어(JSON, r=user/dino, t=내용): \(filePath). 예전 이야기를 물으면 Read로 찾아봐.\n" }
        return s
    }
}
