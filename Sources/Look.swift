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
    {"name":"짧은 한국어 이름","note":"","base":[24줄],"blink":[24줄],"walk":[24줄],"talk":[24줄]}
    (note는 보통 빈 문자열. 아래 '이름 있는 캐릭터'일 때만 친구에게 하는 한마디를 넣어.)

    가장 중요: 작은 도트 아이콘처럼 단순하게
    - 기본 공룡 스프라이트 정도의 단순함이 기준이야. 자세히 그리지 마. 24칸 안에서 한눈에 알아볼 수 있는 것만 그려.
    - 실루엣이 먼저야: 몸이 화면을 넉넉히 채우고(높이 대략 16~20칸), 1칸 굵기의 외곽선(o)으로 모양이 분명해야 해.
    - 색은 외곽선을 포함해 4~6가지만 써. 그라데이션, 질감, 반복 무늬, 1칸짜리 잡점은 쓰지 마.
    - 알아보게 하는 가장 큰 특징 2~3개만 남겨(예: 귀 모양, 대표 색, 꼬리). 작은 장신구, 글자, 로고, 손가락·발가락 같은 세부는 빼.
    - 눈은 흰색(w)+검정(k) 1~2칸 점으로, 기본 공룡과 비슷한 크기와 위치로. 표정이 또렷해야 귀여워.
    - blink/walk/talk 는 base에서 눈·다리·입만 1~2칸 바꾸는 정도로.
    - 그림을 첨부받아도 똑같이 따라 그리지 말고, 24칸 안에서 알아볼 수 있는 핵심만 추린 버전으로 그려.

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
    - 무섭거나 폭력적인 모습은 그리지 마.

    이름 있는 기존 캐릭터 (애니·게임·만화·영화·브랜드 마스코트 등)
    - 원작을 그대로 그리거나, 색이나 부분만 조금 바꾼 사실상 복제본도 만들지 마.
    - 넓은 특징(동물 종류, 대표 색, 크기, 분위기)만 살려서 확실히 새로운 오리지널 캐릭터를 그려.
      원작 고유의 무늬·장신구·실루엣·로고·이름·대사는 넣지 마.
    - name은 원작 이름이 아닌 새 이름으로 짓고, note에 친구 말투로 한마디를 써.
      예: "그 캐릭터를 그대로 그리진 못하지만, 비슷한 느낌의 나만의 새 친구로 그려 봤어!"
    - 사용자가 첨부한 그림이 직접 그린 그림이면 그 모습대로 픽셀로 옮겨도 돼. 유명 캐릭터 그림이면 위 규칙대로 해.

    실제 사물·동물 (치즈 고양이, 펭귄, 소방차 등)
    - 아는 생김새대로 그려.
    - 요청 끝에 [웹 참고 가능]이 붙어 있고, 생김새를 잘 몰라서 제대로 그리기 어려우면 그림 대신
      {"needReference":"검색할 짧은 말"} 만 출력해도 돼. 이름 있는 캐릭터는 절대 검색하지 마.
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

    enum Outcome {
        case look(CustomLook, note: String)
        case needReference(String)
        /// `friendly` for the chat, `detail` (raw error) only behind "자세히 보기".
        case failed(friendly: String, detail: String, auth: Bool)
    }

    /// Reads the AI's reply: a look (with an optional note), a reference request, or a friendly failure.
    static func outcome(reply: String?, error: String?, referenceAllowed: Bool) -> Outcome {
        guard let reply else {
            let e = error ?? ""
            let l = e.lowercased()
            if l.contains("limit") || l.contains("quota") || l.contains("usage") || l.contains("429") {
                return .failed(friendly: "AI 사용량이 다 찼나 봐. 나중에 다시 그려 보자!", detail: e, auth: false)
            }
            if AIConnect.isAuthError(e) { return .failed(friendly: "AI 친구 연결이 끊겼나 봐. 다시 연결해 줄래?", detail: e, auth: true) }
            if e.contains("응답이 없") || e.isEmpty { return .failed(friendly: "AI가 대답을 안 해 줬어. 조금 있다가 다시 해 볼까?", detail: e, auth: false) }
            return .failed(friendly: "지금은 그림을 못 그렸어. 다시 해 볼까?", detail: e, auth: false)
        }
        if let a = reply.firstIndex(of: "{"), let b = reply.lastIndex(of: "}"), a < b,
           let obj = try? JSONSerialization.jsonObject(with: Data(reply[a...b].utf8)) as? [String: Any] {
            if let q = obj["needReference"] as? String, obj["base"] == nil {
                let query = String(q.trimmingCharacters(in: .whitespacesAndNewlines).prefix(40))
                if referenceAllowed && !query.isEmpty { return .needReference(query) }
                return .failed(friendly: "그건 생김새를 잘 몰라서 못 그렸어. 조금 더 자세히 말해 줄래?", detail: "needReference: \(query)", auth: false)
            }
            if let look = validate(obj) {
                let note = String((obj["note"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines).prefix(120))
                return .look(look, note: note)
            }
        }
        return .failed(friendly: "그림 모양이 조금 틀어졌어. 다시 그려 볼까?", detail: String(reply.prefix(300)), auth: false)
    }

    /// Too busy for a 24×24 icon? (more than 8 colours, or many lone single pixels)
    static func tooComplex(_ rows: [String]) -> Bool {
        let g = Grid(rows: rows, w: size)
        var colors = Set<Character>(), lone = 0
        for y in 0..<g.h { for x in 0..<g.w {
            let c = g[x, y]
            guard c != "." else { continue }
            colors.insert(c)
            if g[x - 1, y] != c && g[x + 1, y] != c && g[x, y - 1] != c && g[x, y + 1] != c && c != "o" && c != "k" { lone += 1 }
        } }
        return colors.count > 8 || lone > 12
    }

    static let simplerAsk = "\n방금 그림은 너무 복잡했어. 외곽선 포함 6색 이하, 1칸짜리 잡점 없이, 큰 특징 2~3개만 남겨서 더 단순하게 다시 그려 줘."

    /// One-shot call to the AI without tools (works in kid mode). `completion` runs on the main queue.
    static func generate(description: String?, image: Data?, referenceAllowed: Bool = false, reference: String? = nil,
                         completion: @escaping (Outcome) -> Void) {
        var content: [[String: Any]] = []
        if let image {
            content.append(["type": "image", "source": ["type": "base64", "media_type": "image/png", "data": image.base64EncodedString()]])
        }
        var ask = (description?.isEmpty == false ? description! : "이 그림과 비슷한 모습으로 만들어 줘.")
        if let reference { ask += "\n\n참고한 생김새 (웹에서 찾은 일반 정보):\n\(reference)" }
        if referenceAllowed && reference == nil { ask += "\n[웹 참고 가능]" }
        content.append(["type": "text", "text": "이런 모습의 캐릭터를 그려 줘: \(ask)\nJSON만 출력해."])
        OneShot.run(system: prompt, content: content) { reply, error in
            let out = outcome(reply: reply, error: error, referenceAllowed: referenceAllowed && reference == nil)
            // one automatic "simpler, please" round when the drawing is too busy for a tiny icon
            if case .look(let l, _) = out, tooComplex(l.base), !(description ?? "").hasSuffix(simplerAsk) {
                generate(description: (description ?? "") + simplerAsk, image: image, referenceAllowed: false, reference: reference) { second in
                    if case .look = second { completion(second) } else { completion(out) }
                }
                return
            }
            completion(out)
        }
    }

    static let lookUpPrompt = "너는 그림 참고 자료를 찾는 도우미야. 웹 검색으로 주어진 실제 사물·동물의 일반적인 생김새(모양, 대표 색, 눈에 띄는 특징)를 찾아 한국어로 5줄 이내로 요약해. 이름 있는 캐릭터·작품·브랜드라면 찾지 말고 SKIP 한 단어만 출력해. 링크나 출처는 쓰지 마."

    /// Looks up the general appearance of a real thing or animal with the AI's web tools (approved on a card first).
    static func lookUp(_ query: String, completion: @escaping (String?) -> Void) {
        OneShot.run(system: lookUpPrompt, content: [["type": "text", "text": "찾을 것: \(query)"]], tools: ["WebSearch", "WebFetch"]) { reply, _ in
            let r = reply?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            completion(r.isEmpty || r.uppercased().hasPrefix("SKIP") ? nil : String(r.prefix(600)))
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
