import Foundation

/// Personality: 5 presets expressed as trait values (0…1), fine-tuned over time by the connected AI.
/// The AI judges what to change (`Personality.tune`); the app only validates and applies.
struct PersonalityState: Codable, Equatable {
    var preset = "buddy"
    var traits: [String: Double] = Personality.preset("buddy").traits
    var formal = false
    var facts: [String] = []
    var lastNoteDay = ""
    var turnsSinceTune = 0
}

enum Personality {
    struct Preset { let id: String; let label: String; let how: String; let traits: [String: Double]; let activity: String }
    static let traitKeys = ["warmth", "playfulness", "energy", "verbosity", "curiosity", "emoji"]

    static let presets: [Preset] = [
        Preset(id: "buddy", label: "🤗 다정한 단짝", how: "공감을 먼저 하고, 안부를 묻고 작은 것도 칭찬해.",
               traits: t(0.9, 0.4, 0.5, 0.4, 0.5, 0.3), activity: "normal"),
        Preset(id: "prankster", label: "😜 장난꾸러기", how: "말장난과 가벼운 농담을 좋아해. 하지만 중요하거나 속상한 얘기에선 장난을 멈춰.",
               traits: t(0.6, 0.9, 0.7, 0.3, 0.5, 0.6), activity: "lively"),
        Preset(id: "advisor", label: "🍵 차분한 조언자", how: "침착하게 정리해 주고, 고를 수 있는 선택지를 제안해.",
               traits: t(0.7, 0.2, 0.3, 0.5, 0.4, 0.1), activity: "calm"),
        Preset(id: "cheer", label: "📣 열정 응원단", how: "시작하는 걸 북돋아 주고, 해낸 일은 크게 축하해.",
               traits: t(0.8, 0.5, 0.9, 0.4, 0.4, 0.5), activity: "lively"),
        Preset(id: "explorer", label: "🔭 호기심 탐험가", how: "친구에게 궁금한 걸 묻고, 새로운 걸 같이 해 보자고 제안해.",
               traits: t(0.7, 0.5, 0.6, 0.5, 0.9, 0.3), activity: "normal"),
    ]
    private static func t(_ w: Double, _ p: Double, _ e: Double, _ v: Double, _ c: Double, _ m: Double) -> [String: Double] {
        ["warmth": w, "playfulness": p, "energy": e, "verbosity": v, "curiosity": c, "emoji": m]
    }
    static func preset(_ id: String) -> Preset { presets.first { $0.id == id } ?? presets[0] }

    static var state: PersonalityState {
        get { Store.shared.state.personality }
        set { Store.shared.state.personality = newValue }
    }

    // MARK: Prompt

    /// Friend-like tone rules + the current traits turned into concrete style guidance + remembered facts.
    static func promptSection(_ p: PersonalityState = state) -> String {
        let pr = preset(p.preset)
        func v(_ k: String) -> Double { p.traits[k] ?? pr.traits[k] ?? 0.5 }
        var style: [String] = []
        style.append(v("verbosity") < 0.3 ? "한 번에 1~2문장으로 아주 짧게 말해." : v("verbosity") < 0.6 ? "한 번에 2~3문장 정도로 말해." : "필요하면 3~4문장까지 말해도 돼.")
        style.append(v("playfulness") > 0.7 ? "말장난과 가벼운 농담을 자주 섞어 (심각한 얘기엔 멈춰)." : v("playfulness") > 0.4 ? "가끔 가벼운 농담을 해." : "농담은 거의 하지 마.")
        style.append(v("energy") > 0.7 ? "신나고 활기찬 말투로, 느낌표도 괜찮아." : v("energy") < 0.4 ? "차분하고 느긋한 말투로." : "밝고 편안한 말투로.")
        style.append(v("warmth") > 0.75 ? "공감과 칭찬을 먼저 해." : "담백하게 말하되 필요할 땐 공감해.")
        style.append(v("curiosity") > 0.7 ? "자주 질문을 되돌려 주고, 새로운 걸 같이 해 보자고 제안해." : v("curiosity") < 0.4 ? "질문은 꼭 필요할 때만 해." : "가끔 친구에게 질문을 되돌려 줘.")
        style.append(v("emoji") > 0.5 ? "이모지는 한 번에 1~2개까지 써도 돼." : v("emoji") > 0.2 ? "이모지는 가끔 하나만." : "이모지는 쓰지 마.")
        style.append(p.formal ? "존댓말(해요체)로 말해." : "반말로 말해.")
        var out = """

        성격과 말투 (안전 규칙이 항상 먼저야)
        - 너는 친구이자 파트너야. 기계처럼 말하지 마. 성격: \(pr.label.dropFirst(2)) — \(pr.how)
        \(style.map { "- " + $0 }.joined(separator: "\n"))
        - 좌표, 픽셀, 창 번호, PID, 명령어, 파일 경로, 에러 원문 같은 기술 정보는 대화에 꺼내지 마. 일상 말로 바꿔 말해. 예: "(812,430) 클릭" 대신 "저장 버튼 눌러 볼게!"
        - 도구를 쓰기 전 한 줄 설명도 친구 말투로 ("음악 앱 켜 줄게~"), 결과도 ("다 했어! 바탕화면에 폴더 만들어 뒀어").
        """
        if !p.facts.isEmpty {
            out += "\n- 네가 기억하는 친구 이야기 (자연스럽게만 활용해, 일일이 말하지 마):\n" + p.facts.map { "  · " + $0 }.joined(separator: "\n")
        }
        return out
    }

    // MARK: Tuning (validated)

    static let tunePrompt = """
    너는 데스크톱 펫 공룡의 성격을 친구에게 맞게 조금씩 조정하는 도우미야. 최근 대화를 보고 JSON 하나만 출력해. 다른 말 없이:
    {"deltas":{"warmth":0,"playfulness":0,"energy":0,"verbosity":0,"curiosity":0,"emoji":0},"formal":null,"explicit":false,"facts":["..."],"reason":"한 줄"}

    - deltas: 각 특성(0~1)을 얼마나 바꿀지. 신호가 없으면 0. 암묵적 신호는 ±0.05 이내.
      예) 친구가 짧게 답함 → verbosity −, "ㅋㅋ"·이모지 많음 → playfulness/emoji +, 농담에 반응 없음 → playfulness −,
          고민 상담 → warmth +, 새 주제를 자주 꺼냄 → curiosity +, 신나서 말함 → energy +.
    - 친구가 직접 요청하면("너무 길어", "좀 더 장난쳐 줘", "존댓말 해 줘") explicit을 true로 하고 ±0.2까지. 존댓말/반말 요청은 formal에 true/false, 아니면 null.
    - facts: 지금까지 기억할 친구 이야기의 전체 목록(최대 20개, 짧은 문장). 좋아하는 것, 싫어하는 것, 관심사, 부르는 호칭, 자주 하는 일.
      겹치거나 오래된 건 합치거나 지워. 비밀번호, 주소, 전화번호, 학교 이름, 계좌·카드 번호 같은 민감한 정보는 절대 넣지 마.
      [어린이 모드]라고 되어 있으면 이름과 관심사 정도만 남겨.
    - reason: 바뀐 점을 친구에게 말하듯 한 문장 (예: "요즘 네가 짧은 대답을 좋아해서 간단히 말하고 있어!"). 바뀐 게 없으면 "".
    """

    struct TuneResult { var state: PersonalityState; var changed: Bool; var reason: String }

    static let sensitive: [String] = ["비밀번호", "패스워드", "password", "주소", "전화", "휴대폰", "핸드폰", "번호", "주민", "계좌", "카드", "학교", "@"]
    static func isSensitive(_ fact: String) -> Bool {
        let l = fact.lowercased()
        if sensitive.contains(where: { l.contains($0) }) { return true }
        var run = 0
        for ch in l { if ch.isNumber { run += 1; if run >= 6 { return true } } else if ch != "-" && ch != " " { run = 0 } }
        return false
    }

    /// Applies the AI's JSON to `p` with the app's limits. Returns nil for anything malformed.
    static func apply(_ obj: [String: Any], to p: PersonalityState) -> TuneResult? {
        guard let deltas = obj["deltas"] as? [String: Any] else { return nil }
        let explicit = obj["explicit"] as? Bool ?? false
        let step = explicit ? 0.2 : 0.05
        let base = preset(p.preset).traits
        var out = p
        var changed = false
        for k in traitKeys {
            guard let d = (deltas[k] as? NSNumber)?.doubleValue, d.isFinite, d != 0 else { continue }
            let cur = p.traits[k] ?? base[k] ?? 0.5
            var nv = min(1, max(0, cur + max(-step, min(step, d))))
            if !explicit, let b = base[k] { nv = min(b + 0.3, max(b - 0.3, nv)) }   // implicit drift stays near the preset
            if abs(nv - cur) > 0.0001 { out.traits[k] = (nv * 1000).rounded() / 1000; changed = true }
        }
        if explicit, let f = obj["formal"] as? Bool, f != p.formal { out.formal = f; changed = true }
        if let facts = obj["facts"] as? [String] {
            var seen = Set<String>()
            let clean = facts.map { String($0.trimmingCharacters(in: .whitespacesAndNewlines).prefix(60)) }
                .filter { !$0.isEmpty && !isSensitive($0) && seen.insert($0).inserted }
            out.facts = Array(clean.prefix(20))
        }
        var reason = (obj["reason"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if reason.count > 80 { reason = String(reason.prefix(80)) }
        return TuneResult(state: out, changed: changed, reason: reason)
    }

    static func parse(_ text: String, current: PersonalityState) -> TuneResult? {
        guard let a = text.firstIndex(of: "{"), let b = text.lastIndex(of: "}"), a < b,
              let obj = try? JSONSerialization.jsonObject(with: Data(text[a...b].utf8)) as? [String: Any] else { return nil }
        return apply(obj, to: current)
    }

    /// Asks the AI (no tools) to look at the recent conversation and suggest small adjustments.
    static func tune(recent: [String], kidMode: Bool, completion: @escaping (TuneResult?) -> Void) {
        let p = state
        let traits = traitKeys.map { "\($0)=\(String(format: "%.2f", p.traits[$0] ?? 0.5))" }.joined(separator: ", ")
        let text = """
        \(kidMode ? "[어린이 모드]" : "[보호자/일반 모드]")
        현재 성격: \(preset(p.preset).label) · \(traits) · \(p.formal ? "존댓말" : "반말")
        지금 기억 중인 이야기: \(p.facts.isEmpty ? "(없음)" : p.facts.joined(separator: " / "))

        최근 대화:
        \(recent.suffix(24).joined(separator: "\n"))

        JSON만 출력해.
        """
        OneShot.run(system: tunePrompt, content: [["type": "text", "text": text]]) { reply, _ in
            completion(reply.flatMap { parse($0, current: state) })
        }
    }
}

/// A single tool-less `claude -p` request (works in kid mode). Used by Designer and Personality.
enum OneShot {
    static func run(system: String, content: [[String: Any]], timeout: TimeInterval = 180, tools: [String] = [],
                    completion: @escaping (_ reply: String?, _ error: String?) -> Void) {
        if let ad = Adapter.active {
            if !tools.isEmpty { completion(nil, "웹에서 찾아보기는 Claude에 연결했을 때만 돼요."); return }
            let (text, images) = Adapter.split(content)
            if !images.isEmpty && !ad.supportsImages { completion(nil, "연결된 AI(\(ad.name))는 그림을 볼 수 없어요. 글로 설명해 줘!"); return }
            let req = Adapter.request(system: system, messages: [["role": "user", "content": text]], images: images,
                                      wantJson: system.contains("JSON"))
            Adapter.run(ad, request: req, timeout: min(timeout, Adapter.timeout)) { r, e, _ in completion(r, e) }
            return
        }
        guard let claude = Brain.findClaude() else { completion(nil, "Claude Code(claude)를 찾을 수 없어요."); return }
        let msg: [String: Any] = ["type": "user", "message": ["role": "user", "content": content]]
        let p = Process()
        p.executableURL = URL(fileURLWithPath: claude)
        p.arguments = ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                       "--tools", tools.joined(separator: ","), "--append-system-prompt", system]
            + (tools.isEmpty ? [] : ["--allowedTools", tools.joined(separator: ",")])   // already approved on a card
        p.currentDirectoryURL = URL(fileURLWithPath: NSTemporaryDirectory())
        var env = ProcessInfo.processInfo.environment
        let home = NSHomeDirectory()
        env["PATH"] = (["\(home)/.local/bin", "/usr/local/bin", "/opt/homebrew/bin", "\(home)/.npm-global/bin"]
                       + [env["PATH"] ?? "/usr/bin:/bin"]).joined(separator: ":")
        p.environment = env
        let inPipe = Pipe(), outPipe = Pipe(), errPipe = Pipe()
        p.standardInput = inPipe; p.standardOutput = outPipe; p.standardError = errPipe
        DispatchQueue.global().async {
            func finish(_ r: String?, _ e: String?) { DispatchQueue.main.async { completion(r, e) } }
            do { try p.run() } catch { finish(nil, error.localizedDescription); return }
            if var data = try? JSONSerialization.data(withJSONObject: msg) {
                data.append(0x0A)
                try? inPipe.fileHandleForWriting.write(contentsOf: data)
            }
            try? inPipe.fileHandleForWriting.close()
            let killer = DispatchWorkItem { if p.isRunning { p.terminate() } }
            DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: killer)
            let out = outPipe.fileHandleForReading.readDataToEndOfFile()
            let errText = String(data: errPipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
            p.waitUntilExit()
            killer.cancel()
            var reply = ""
            for line in out.split(separator: 0x0A) {
                guard let o = try? JSONSerialization.jsonObject(with: Data(line)) as? [String: Any] else { continue }
                if o["type"] as? String == "result", let r = o["result"] as? String { reply = r }
                else if o["type"] as? String == "assistant", reply.isEmpty,
                        let c = (o["message"] as? [String: Any])?["content"] as? [[String: Any]] {
                    reply += c.compactMap { $0["text"] as? String }.joined()
                }
            }
            if ProcessInfo.processInfo.environment["DINOPET_DEBUG"] != nil { FileHandle.standardError.write(Data(("REPLY\n" + reply + "\n").utf8)) }
            if reply.isEmpty { finish(nil, errText.isEmpty ? "응답이 없었어요." : String(errText.suffix(300))) }
            else { finish(reply, nil) }
        }
    }
}
