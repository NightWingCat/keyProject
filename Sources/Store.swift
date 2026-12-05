import Foundation

struct PetState: Codable {
    var hatched = false
    var name = "디노"
    var bornAt: Date?
    var scale = 4
    var sound = true
    var sessionId: String?

    // companion
    var friendName: String?
    var bond = 0
    var lastFedAt: Date?
    var kidMode = true
    var voice = true
    var voiceName = "Yuna"
    var bondDay = ""          // yyyy-MM-dd of the counters below
    var petToday = 0
    var chatBondToday = 0
    var lastVisitDay = ""
    var roam = true           // hop onto other windows
    var moveRule = "floor"    // "floor" | "desktop" (walk anywhere on the desktop)
    var customLook: CustomLook?   // a look drawn by the AI instead of the dinosaur
    var showDecor = true      // growth decorations (scarf, wings, crown)
    var designAsk = true      // ask (AI usage notice) before drawing a new look
    var learnPersonality = true   // background personality tuning calls
    // nearby friend dinos (same LAN)
    var lanEnabled = false
    var lanName: String?          // name shown to coworkers
    var lanNoticeShown = false
    var lanPeers: [LanPeerRecord] = []          // paired dinos (pinned public keys)
    var lanLooks: [String: SharedLook] = [:]    // their looks, by peer id (never our own customLook)
    var lanShareLook = true
    var lanVisits = true          // paired friends' dinos stay on my desktop
    var lanHidden: [String] = []                // friend dinos hidden on my screen only
    var lanMaxShown = 3                         // at most this many friend dinos on screen
    var lanOutbox: [String: String] = [:]       // peer id → encrypted queue of messages for when they're back
    var lanPendingUnpair: [LanPeerRecord] = []  // "we cut the connection" still to be told
    // external AI adapter (Claude stays the default)
    var adapterHash: String?      // SHA-256 of the adapter.json the user approved
    var adapterName: String?
    var toolsAutoAllow = false    // computer control: asked once, allowed → no more approval cards
    var nameAsked = false
    var stayPut = true            // dinos stay where they are unless told to move (come here, feed, play…)
    var lanFriendSpots: [String: [Double]] = [:]   // where I put each friend dino (x, y)         // asked for the friend's name once; skipping it doesn't bring the question back
    var activity = "normal"   // "calm" | "normal" | "lively"
    var personality = PersonalityState()

    init() {}

    // Decode field by field so older state files (missing keys) keep working.
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let d = PetState()
        hatched = try c.decodeIfPresent(Bool.self, forKey: .hatched) ?? d.hatched
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? d.name
        bornAt = try c.decodeIfPresent(Date.self, forKey: .bornAt)
        scale = try c.decodeIfPresent(Int.self, forKey: .scale) ?? d.scale
        sound = try c.decodeIfPresent(Bool.self, forKey: .sound) ?? d.sound
        sessionId = try c.decodeIfPresent(String.self, forKey: .sessionId)
        friendName = try c.decodeIfPresent(String.self, forKey: .friendName)
        bond = try c.decodeIfPresent(Int.self, forKey: .bond) ?? d.bond
        lastFedAt = try c.decodeIfPresent(Date.self, forKey: .lastFedAt)
        kidMode = try c.decodeIfPresent(Bool.self, forKey: .kidMode) ?? d.kidMode
        voice = try c.decodeIfPresent(Bool.self, forKey: .voice) ?? d.voice
        voiceName = try c.decodeIfPresent(String.self, forKey: .voiceName) ?? d.voiceName
        bondDay = try c.decodeIfPresent(String.self, forKey: .bondDay) ?? d.bondDay
        petToday = try c.decodeIfPresent(Int.self, forKey: .petToday) ?? d.petToday
        chatBondToday = try c.decodeIfPresent(Int.self, forKey: .chatBondToday) ?? d.chatBondToday
        lastVisitDay = try c.decodeIfPresent(String.self, forKey: .lastVisitDay) ?? d.lastVisitDay
        roam = try c.decodeIfPresent(Bool.self, forKey: .roam) ?? d.roam
        moveRule = try c.decodeIfPresent(String.self, forKey: .moveRule) ?? d.moveRule
        customLook = try? c.decodeIfPresent(CustomLook.self, forKey: .customLook)
        showDecor = try c.decodeIfPresent(Bool.self, forKey: .showDecor) ?? d.showDecor
        designAsk = try c.decodeIfPresent(Bool.self, forKey: .designAsk) ?? d.designAsk
        learnPersonality = try c.decodeIfPresent(Bool.self, forKey: .learnPersonality) ?? d.learnPersonality
        lanEnabled = try c.decodeIfPresent(Bool.self, forKey: .lanEnabled) ?? d.lanEnabled
        lanName = try c.decodeIfPresent(String.self, forKey: .lanName)
        lanNoticeShown = try c.decodeIfPresent(Bool.self, forKey: .lanNoticeShown) ?? d.lanNoticeShown
        lanPeers = (try? c.decodeIfPresent([LanPeerRecord].self, forKey: .lanPeers)) ?? d.lanPeers
        lanLooks = (try? c.decodeIfPresent([String: SharedLook].self, forKey: .lanLooks)) ?? d.lanLooks
        lanShareLook = try c.decodeIfPresent(Bool.self, forKey: .lanShareLook) ?? d.lanShareLook
        lanVisits = try c.decodeIfPresent(Bool.self, forKey: .lanVisits) ?? d.lanVisits
        lanHidden = (try? c.decodeIfPresent([String].self, forKey: .lanHidden)) ?? d.lanHidden
        lanMaxShown = (try? c.decodeIfPresent(Int.self, forKey: .lanMaxShown)) ?? d.lanMaxShown
        lanOutbox = (try? c.decodeIfPresent([String: String].self, forKey: .lanOutbox)) ?? d.lanOutbox
        lanPendingUnpair = (try? c.decodeIfPresent([LanPeerRecord].self, forKey: .lanPendingUnpair)) ?? d.lanPendingUnpair
        adapterHash = try c.decodeIfPresent(String.self, forKey: .adapterHash)
        adapterName = try c.decodeIfPresent(String.self, forKey: .adapterName)
        nameAsked = try c.decodeIfPresent(Bool.self, forKey: .nameAsked) ?? (friendName != nil)
        stayPut = try c.decodeIfPresent(Bool.self, forKey: .stayPut) ?? true
        toolsAutoAllow = try c.decodeIfPresent(Bool.self, forKey: .toolsAutoAllow) ?? false
        lanFriendSpots = (try? c.decodeIfPresent([String: [Double]].self, forKey: .lanFriendSpots)) ?? [:]
        if bornAt != nil { hatched = true }            // hatched once = hatched for good
        activity = try c.decodeIfPresent(String.self, forKey: .activity) ?? d.activity
        personality = (try? c.decodeIfPresent(PersonalityState.self, forKey: .personality)) ?? d.personality
    }
}

final class Store {
    static let shared = Store()

    let dir: URL
    private let file: URL
    var state: PetState { didSet { save() } }

    private init() {
        if let custom = ProcessInfo.processInfo.environment["DINOPET_STATE_DIR"] {   // tests use a throwaway state
            dir = URL(fileURLWithPath: custom, isDirectory: true)
        } else {
            dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
                .appendingPathComponent("DinoPet", isDirectory: true)
        }
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        file = dir.appendingPathComponent("state.json")
        state = Store.load(dir: dir, file: file)
    }

    /// state.json → last good copy (state.bak.json) → new pet. A file that can't be read is never overwritten:
    /// it is kept as state.broken-<time>.json first. Every good read refreshes state.bak.json.
    static func load(dir: URL, file: URL) -> PetState {
        let fm = FileManager.default
        let bak = dir.appendingPathComponent("state.bak.json")
        func read(_ u: URL) -> PetState? {
            guard let d = try? Data(contentsOf: u) else { return nil }
            return try? JSONDecoder.iso.decode(PetState.self, from: d)
        }
        if let s = read(file) {
            try? fm.removeItem(at: bak)
            try? fm.copyItem(at: file, to: bak)
            return s
        }
        if fm.fileExists(atPath: file.path) {
            let f = DateFormatter(); f.dateFormat = "yyyyMMdd-HHmmss"; f.locale = Locale(identifier: "en_US_POSIX")
            try? fm.copyItem(at: file, to: dir.appendingPathComponent("state.broken-\(f.string(from: Date())).json"))
        }
        return read(bak) ?? PetState()
    }

    private func save() {
        if let data = try? JSONEncoder.iso.encode(state) { try? data.write(to: file, options: .atomic) }
    }

    var ageDays: Int {
        guard let born = state.bornAt else { return 0 }
        return Calendar.current.dateComponents([.day], from: Calendar.current.startOfDay(for: born),
                                               to: Calendar.current.startOfDay(for: Date())).day ?? 0
    }

    static func dayKey(_ d: Date = Date()) -> String {
        let f = DateFormatter(); f.dateFormat = "yyyy-MM-dd"; f.locale = Locale(identifier: "en_US_POSIX")
        return f.string(from: d)
    }
}

extension JSONDecoder {
    static let iso: JSONDecoder = { let d = JSONDecoder(); d.dateDecodingStrategy = .iso8601; return d }()
}

extension JSONEncoder {
    static let iso: JSONEncoder = { let e = JSONEncoder(); e.dateEncodingStrategy = .iso8601; e.outputFormatting = .prettyPrinted; return e }()
}
