import Foundation

/// Friendship, growth stages, greetings and voice: the "companion" side of the pet.
enum Companion {
    struct Stage { let level: Int; let name: String; let minBond: Int }

    static let stages = [
        Stage(level: 0, name: "아기 공룡", minBond: 0),
        Stage(level: 1, name: "꼬마 공룡", minBond: 30),
        Stage(level: 2, name: "씩씩한 공룡", minBond: 100),
        Stage(level: 3, name: "대장 공룡", minBond: 250),
    ]

    static func stage(for bond: Int) -> Stage { stages.last { bond >= $0.minBond } ?? stages[0] }
    static var stage: Stage { stage(for: Store.shared.state.bond) }

    /// Progress inside the current stage as filled/empty hearts.
    static var heartsText: String {
        let bond = Store.shared.state.bond
        let s = stage(for: bond)
        guard let next = stages.first(where: { $0.minBond > bond }) else { return "♥♥♥♥♥" }
        let p = Double(bond - s.minBond) / Double(next.minBond - s.minBond)
        let filled = min(4, Int(p * 5))
        return String(repeating: "♥", count: filled + 1) + String(repeating: "♡", count: 4 - filled)
    }

    enum Reason { case chat, pet, feed, visit }

    /// Adds friendship points (with daily caps). Returns the new stage if it just grew.
    @discardableResult
    static func addBond(_ reason: Reason) -> Stage? {
        let store = Store.shared
        var s = store.state
        let today = Store.dayKey()
        if s.bondDay != today { s.bondDay = today; s.petToday = 0; s.chatBondToday = 0 }
        let before = stage(for: s.bond).level
        switch reason {
        case .chat:
            guard s.chatBondToday < 40 else { store.state = s; return nil }
            s.chatBondToday += 2; s.bond += 2
        case .pet:
            guard s.petToday < 10 else { store.state = s; return nil }
            s.petToday += 1; s.bond += 1
        case .feed: s.bond += 5
        case .visit: s.bond += 3
        }
        store.state = s
        let after = stage(for: s.bond)
        return after.level > before ? after : nil
    }

    static var friend: String { Store.shared.state.friendName ?? "친구" }

    static var canEat: Bool {
        guard let last = Store.shared.state.lastFedAt else { return true }
        return Date().timeIntervalSince(last) > 3 * 3600
    }

    static var isHungry: Bool {
        guard let last = Store.shared.state.lastFedAt else { return Store.shared.state.hatched }
        return Date().timeIntervalSince(last) > 6 * 3600
    }

    static func greeting() -> String {
        let h = Calendar.current.component(.hour, from: Date())
        let f = friend
        switch h {
        case 5..<11: return ["좋은 아침이야, \(f)! ☀️ 잘 잤어?", "\(f), 일어났구나! 오늘도 같이 놀자!"].randomElement()!
        case 11..<17: return ["안녕 \(f)! 오늘 뭐 했어?", "\(f) 왔다! 기다렸어 🦖"].randomElement()!
        case 17..<21: return ["\(f), 저녁이다~ 오늘 하루 어땠어?", "\(f)! 오늘 재밌는 일 있었어?"].randomElement()!
        default: return "\(f)… 밤이 늦었어. 나 졸려 😴 우리 내일 또 놀자!"
        }
    }

    static var isBedtime: Bool {
        let h = Calendar.current.component(.hour, from: Date())
        return h >= 21 || h < 6
    }

    /// "나는 민수야" → "민수"
    static func extractName(_ raw: String) -> String {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters))
        for prefix in ["내 이름은 ", "제 이름은 ", "나는 ", "저는 ", "난 ", "전 ", "이름은 "] where s.hasPrefix(prefix) {
            s = String(s.dropFirst(prefix.count))
        }
        for suffix in ["이라고 해", "라고 해", "입니다", "이에요", "예요", "이야", "야", "요"] where s.hasSuffix(suffix) && s.count > suffix.count + 1 {
            s = String(s.dropLast(suffix.count)); break
        }
        s = s.trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters))
        return String(s.prefix(10))
    }

    static func timeNote() -> String {
        let f = DateFormatter(); f.dateFormat = "a h시 m분"; f.locale = Locale(identifier: "ko_KR")
        return f.string(from: Date())
    }
}

/// Reads the dinosaur's words aloud with the macOS `say` voices.
enum Speaker {
    static let voices: [(label: String, id: String)] = [
        ("유나", "Yuna"),
        ("플로", "Flo (한국어(대한민국))"),
        ("샌디", "Sandy (한국어(대한민국))"),
        ("셸리", "Shelley (한국어(대한민국))"),
    ]
    private static var proc: Process?

    static func speak(_ text: String) {
        guard Store.shared.state.voice else { return }
        let clean = sanitize(text)
        guard !clean.isEmpty else { return }
        stop()
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/say")
        p.arguments = ["-v", Store.shared.state.voiceName, "-r", "185", clean]
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        try? p.run()
        proc = p
    }

    static func stop() {
        if let p = proc, p.isRunning { p.terminate() }
        proc = nil
    }

    static func sanitize(_ text: String) -> String {
        var out = ""
        for scalar in text.unicodeScalars {
            if scalar.properties.isEmojiPresentation || (scalar.properties.isEmoji && scalar.value > 0x2000) { continue }
            if scalar.value == 0xFE0F || scalar.value == 0x200D { continue }
            if "`*#_~>|[]{}♥♡".unicodeScalars.contains(scalar) { continue }
            out.unicodeScalars.append(scalar)
        }
        return String(out.replacingOccurrences(of: "\n", with: " ").prefix(400))
            .trimmingCharacters(in: .whitespaces)
    }
}
