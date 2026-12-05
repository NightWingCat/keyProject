import CoreGraphics
import Foundation

/// Approved computer-use steps that press keys or click wait here until the user has stopped
/// typing / moving the mouse for a moment, so the dinosaur's input never mixes with theirs.
final class ActionQueue {
    struct Item { let id: String; let tool: String; let input: [String: Any]; let summary: String }

    private(set) var items: [Item] = []
    var quietSeconds: Double = 1.5
    /// Seconds since the last keyboard/mouse input (injectable for tests).
    var idleSeconds: () -> Double = ActionQueue.systemIdleSeconds

    var count: Int { items.count }
    func add(_ item: Item) { items.append(item) }

    /// The next step to run, if the user has been quiet long enough.
    func next() -> Item? {
        guard !items.isEmpty, idleSeconds() >= quietSeconds else { return nil }
        return items.removeFirst()
    }

    var waiting: Bool { !items.isEmpty && idleSeconds() < quietSeconds }

    @discardableResult
    func cancelAll() -> [Item] { defer { items.removeAll() }; return items }

    static func systemIdleSeconds() -> Double {
        CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: CGEventType(rawValue: ~0)!)
    }

    /// Esc held down right now (polled; no Accessibility permission needed).
    static func escapePressed() -> Bool { CGEventSource.keyState(.combinedSessionState, key: 0x35) }

    /// Steps that simulate keyboard/mouse input (and so must not collide with the user's own).
    static func needsQuiet(tool: String, input: [String: Any]) -> Bool {
        guard let cmd = (input["command"] as? String)?.lowercased() else { return false }
        let mac = cmd.contains("system events") && ["keystroke", "key code", "click"].contains { cmd.contains($0) }
        let tools = ["cliclick", "xdotool", "sendkeys", "mouse_event", "keybd_event", "sendinput", "setcursorpos", "appactivate"]
        return mac || tools.contains { cmd.contains($0) }
    }
}
