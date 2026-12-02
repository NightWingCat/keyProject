import Foundation

struct PetState: Codable {
    var hatched = false
    var name = "디노"
    var bornAt: Date?
    var scale = 4
    var sound = true
    var sessionId: String?
}

final class Store {
    static let shared = Store()

    let dir: URL
    private let file: URL
    var state: PetState { didSet { save() } }

    private init() {
        dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("DinoPet", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        file = dir.appendingPathComponent("state.json")
        if let data = try? Data(contentsOf: file),
           let s = try? JSONDecoder.iso.decode(PetState.self, from: data) {
            state = s
        } else {
            state = PetState()
        }
    }

    private func save() {
        if let data = try? JSONEncoder.iso.encode(state) { try? data.write(to: file, options: .atomic) }
    }

    var ageDays: Int {
        guard let born = state.bornAt else { return 0 }
        return Calendar.current.dateComponents([.day], from: Calendar.current.startOfDay(for: born),
                                               to: Calendar.current.startOfDay(for: Date())).day ?? 0
    }
}

extension JSONDecoder {
    static let iso: JSONDecoder = { let d = JSONDecoder(); d.dateDecodingStrategy = .iso8601; return d }()
}

extension JSONEncoder {
    static let iso: JSONEncoder = { let e = JSONEncoder(); e.dateEncodingStrategy = .iso8601; e.outputFormatting = .prettyPrinted; return e }()
}
