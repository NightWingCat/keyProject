import AppKit

/// A look drawn by the AI: 24 rows of 24 palette characters per frame.
struct CustomLook: Codable, Equatable {
    var name: String
    var base: [String]
    var blink: [String]
    var walk: [String]
    var talk: [String]
}

/// The frames the pet is drawn with: the built-in dinosaur, or a custom look (or a preview of one).
enum Look {
    static var preview: CustomLook? { didSet { refresh() } }
    static var active: CustomLook? { preview ?? Store.shared.state.customLook }

    private(set) static var base = Sprites.dino
    private(set) static var blink = Sprites.dinoBlink
    private(set) static var walk = Sprites.dinoWalk
    private(set) static var talk = Sprites.dinoTalk
    private(set) static var sleep = Sprites.dinoSleep
    private(set) static var happy = Sprites.dinoHappy

    static func refresh() {
        if let c = active {
            base = Grid(rows: c.base, w: Sprites.size)
            blink = Grid(rows: c.blink, w: Sprites.size)
            walk = Grid(rows: c.walk, w: Sprites.size)
            talk = Grid(rows: c.talk, w: Sprites.size)
            sleep = blink
            happy = base
        } else {
            base = Sprites.dino; blink = Sprites.dinoBlink; walk = Sprites.dinoWalk
            talk = Sprites.dinoTalk; sleep = Sprites.dinoSleep; happy = Sprites.dinoHappy
        }
    }

    /// Growth decorations (scarf, wings, crown) unless turned off in the menu.
    static func dressed(_ g: Grid, stage: Int) -> Grid {
        Store.shared.state.showDecor ? Sprites.dressed(g, stage: stage) : g
    }
}

/// Asks the connected AI (Claude Code, no tools) to draw a new look as JSON. The app only
/// validates, previews and saves what comes back — nothing is drawn by hand-written rules.
enum Designer {
    static let size = 24
    static var allowed: Set<Character> { Set(Palette.colors.keys).union(["."]) }

    static let prompt = """
    너는 데스크톱 펫용 24×24 도트(픽셀) 캐릭터 디자이너야. 사용자가 글이나 그림으로 원하는 모습을 주면, 그 느낌을 살린 귀여운 오리지널 캐릭터를 그려.
    반드시 JSON 하나만 출력해. 설명이나 코드 블록 표시 없이 이 형식 그대로:
    {"name":"짧은 한국어 이름","base":[24줄],"blink":[24줄],"walk":[24줄],"talk":[24줄]}

    규칙
    - 각 프레임은 문자열 24개, 각 문자열은 정확히 24글자. 한 글자 = 한 픽셀.
    - '.' 은 투명. 그 밖에는 아래 글자만 써:
      o 아주 진한 초록-검정(외곽선) · k 검정 · w 흰색 · D 진회색 · G 회색
      g 연두 · d 진초록 · l 연한 연두 · E 에메랄드 · a 민트 · A 청록
      B 파랑 · U 하늘색 · N 남색 · C 시안 · z 아주 연한 하늘
      P 보라 · V 연보라 · M 진분홍 · p 분홍(볼) · I 연분홍 · h 빨강-분홍
      r 빨강 · R 진빨강 · m 적갈색(입) · O 주황 · s 주황-노랑 · y 노랑 · Y 황토
      S 크림 · e 아이보리 · f 베이지 · T 황갈색 · W 갈색 · n 진갈색 · b 어두운 갈색 · x 아주 진한 갈색
    - 캐릭터는 오른쪽을 바라봐. 몸 전체를 외곽선(o 또는 k)으로 둘러.
    - 발(바닥)은 22번 줄(0부터 셈)에 닿고, 23번 줄과 0~1번 줄은 비워 둬. 가로로는 대략 2~21칸 안에 그려.
    - 눈은 또렷하게 (흰자 w + 눈동자 k 같은 식으로). 귀엽고 어린이에게 친근하게.
    - blink: base와 같고 눈만 감은 모습(눈 자리를 몸 색이나 가로줄로).
    - walk: base와 같고 다리·아랫부분만 걷는 자세로 살짝 다르게.
    - talk: base와 같고 입을 벌린 모습.
    - 무섭거나 폭력적인 모습은 그리지 마. 실존 캐릭터나 브랜드를 그대로 베끼지 말고 비슷한 느낌의 오리지널로 만들어.
    """

    /// Checks size, characters and that the figure is not (almost) empty. Missing frames fall back to `base`.
    static func validate(_ obj: [String: Any]) -> CustomLook? {
        // The AI is sometimes off by a pixel or two: pad/trim up to 2 rows or columns, reject anything worse.
        func frame(_ key: String) -> [String]? {
            guard var rows = obj[key] as? [String], abs(rows.count - size) <= 2 else { return nil }
            while rows.count > size { if rows.last?.allSatisfy({ $0 == "." }) == true { rows.removeLast() } else { rows.removeFirst() } }
            while rows.count < size { rows.insert(String(repeating: ".", count: size), at: 0) }
            var out: [String] = []
            for r in rows {
                guard abs(r.count - size) <= 2, r.allSatisfy(allowed.contains) else { return nil }
                out.append(r.count >= size ? String(r.prefix(size)) : r + String(repeating: ".", count: size - r.count))
            }
            return out
        }
        guard let base = frame("base") else { return nil }
        let filled = base.reduce(0) { $0 + $1.filter { $0 != "." }.count }
        guard filled >= 40 else { return nil }
        var name = (obj["name"] as? String ?? "새 친구").trimmingCharacters(in: .whitespacesAndNewlines)
        if name.isEmpty { name = "새 친구" }
        return CustomLook(name: String(name.prefix(20)), base: base,
                          blink: frame("blink") ?? base, walk: frame("walk") ?? base, talk: frame("talk") ?? base)
    }

    /// Finds the JSON object in the model's reply and validates it.
    static func parse(_ text: String) -> CustomLook? {
        guard let a = text.firstIndex(of: "{"), let b = text.lastIndex(of: "}"), a < b,
              let obj = try? JSONSerialization.jsonObject(with: Data(text[a...b].utf8)) as? [String: Any] else { return nil }
        return validate(obj)
    }

    /// Image → PNG, at most 512 px on the long side (keeps the request small).
    static func pngData(fromFile path: String) -> Data? {
        guard let img = NSImage(contentsOfFile: path) else { return nil }
        return pngData(img)
    }
    static func pngData(_ img: NSImage) -> Data? {
        guard let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        let k = min(1, 512 / CGFloat(max(cg.width, cg.height)))
        let w = max(1, Int(CGFloat(cg.width) * k)), h = max(1, Int(CGFloat(cg.height) * k))
        guard let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: w, pixelsHigh: h, bitsPerSample: 8, samplesPerPixel: 4,
                                         hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)
        else { return nil }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
        NSGraphicsContext.current?.imageInterpolation = .high
        NSGraphicsContext.current?.cgContext.draw(cg, in: CGRect(x: 0, y: 0, width: w, height: h))
        NSGraphicsContext.restoreGraphicsState()
        return rep.representation(using: .png, properties: [:])
    }

    /// One-shot call to `claude -p` without tools (works in kid mode). `completion` runs on the main queue.
    static func generate(description: String?, image: Data?, completion: @escaping (CustomLook?, String?) -> Void) {
        guard let claude = Brain.findClaude() else {
            completion(nil, "Claude Code(claude)를 찾을 수 없어요."); return
        }
        var content: [[String: Any]] = []
        if let image {
            content.append(["type": "image", "source": ["type": "base64", "media_type": "image/png", "data": image.base64EncodedString()]])
        }
        let ask = (description?.isEmpty == false ? description! : "이 그림과 비슷한 모습으로 만들어 줘.")
        content.append(["type": "text", "text": "이런 모습의 캐릭터를 그려 줘: \(ask)\nJSON만 출력해."])
        let msg: [String: Any] = ["type": "user", "message": ["role": "user", "content": content]]

        let p = Process()
        p.executableURL = URL(fileURLWithPath: claude)
        p.arguments = ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                       "--tools", "", "--append-system-prompt", prompt]
        p.currentDirectoryURL = URL(fileURLWithPath: NSTemporaryDirectory())
        var env = ProcessInfo.processInfo.environment
        let home = NSHomeDirectory()
        env["PATH"] = (["\(home)/.local/bin", "/usr/local/bin", "/opt/homebrew/bin", "\(home)/.npm-global/bin"]
                       + [env["PATH"] ?? "/usr/bin:/bin"]).joined(separator: ":")
        p.environment = env
        let inPipe = Pipe(), outPipe = Pipe(), errPipe = Pipe()
        p.standardInput = inPipe; p.standardOutput = outPipe; p.standardError = errPipe

        DispatchQueue.global().async {
            func finish(_ look: CustomLook?, _ err: String?) { DispatchQueue.main.async { completion(look, err) } }
            do { try p.run() } catch { finish(nil, error.localizedDescription); return }
            if var data = try? JSONSerialization.data(withJSONObject: msg) {
                data.append(0x0A)
                try? inPipe.fileHandleForWriting.write(contentsOf: data)
            }
            try? inPipe.fileHandleForWriting.close()
            let killer = DispatchWorkItem { if p.isRunning { p.terminate() } }
            DispatchQueue.global().asyncAfter(deadline: .now() + 180, execute: killer)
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
            if let look = parse(reply) { finish(look, nil) }
            else {
                let why = reply.isEmpty ? String(errText.suffix(300)) : "그림 형식이 맞지 않았어요."
                finish(nil, why.isEmpty ? "응답이 없었어요." : why)
            }
        }
    }

    /// "고양이 모습으로 바꿔 줘", "로봇으로 변신해" …
    static func isRequest(_ text: String) -> Bool {
        if text.contains("변신") { return true }
        let what = ["외형", "모습", "모양", "생김새"].contains { text.contains($0) }
        let change = ["바꿔", "바꾸", "바뀌", "만들어", "그려"].contains { text.contains($0) }
        return what && change
    }
}
