import AppKit

// MARK: - Palette

func hexColor(_ v: Int, _ a: CGFloat = 1) -> NSColor {
    NSColor(srgbRed: CGFloat((v >> 16) & 255) / 255,
            green: CGFloat((v >> 8) & 255) / 255,
            blue: CGFloat(v & 255) / 255,
            alpha: a)
}

enum Palette {
    static let colors: [Character: NSColor] = [
        "o": hexColor(0x1B3A1F), // outline
        "g": hexColor(0x6CC24A), // body
        "d": hexColor(0x3F8F35), // shade
        "l": hexColor(0xD7F0A0), // belly
        "w": hexColor(0xFFFFFF), // eye white / highlight
        "k": hexColor(0x151515), // pupil
        "p": hexColor(0xFF9FB0), // cheek
        "s": hexColor(0xFFB43B), // spikes
        "m": hexColor(0x7A2E2E), // mouth
        "b": hexColor(0x5A4632), // egg outline
        "e": hexColor(0xFFF3D6), // egg shell
        "f": hexColor(0xE3CDA0), // egg shade
        "c": hexColor(0x7BC96F), // egg spots
        "x": hexColor(0x3A2A1A), // crack
        "y": hexColor(0xFFF27A), // sparkle
        "h": hexColor(0xFF5A7A), // heart
        "z": hexColor(0xBFD7FF), // zzz / dots
        "r": hexColor(0xE8453C), // scarf / apple
        "R": hexColor(0xA82A24), // scarf shade
        "a": hexColor(0x8FE3E0), // wing
        "A": hexColor(0x4FB3B0), // wing shade
        "Y": hexColor(0xC98A12), // crown shade
        "n": hexColor(0x6B4A2B), // stem
        // extra colours for custom looks drawn by the AI (Designer)
        "B": hexColor(0x3B82F6), // blue
        "U": hexColor(0x93C5FD), // light blue
        "N": hexColor(0x1E3A8A), // navy
        "C": hexColor(0x22D3EE), // cyan
        "E": hexColor(0x10B981), // emerald
        "P": hexColor(0x8B5CF6), // purple
        "V": hexColor(0xD8B4FE), // lavender
        "M": hexColor(0xEC4899), // magenta
        "I": hexColor(0xFBCFE8), // light pink
        "O": hexColor(0xF97316), // orange
        "S": hexColor(0xFDE68A), // cream
        "T": hexColor(0xD2A679), // tan
        "W": hexColor(0x8B5A2B), // brown
        "G": hexColor(0x9CA3AF), // gray
        "D": hexColor(0x4B5563), // dark gray
    ]
}

// MARK: - Grid

struct Grid {
    let w: Int
    let h: Int
    var px: [Character]

    init(w: Int, h: Int, fill: Character = ".") {
        self.w = w; self.h = h
        px = Array(repeating: fill, count: w * h)
    }

    /// Rows shorter than `w` are padded with transparent pixels, longer ones are cut.
    init(rows: [String], w: Int? = nil) {
        let width = w ?? rows.map { $0.count }.max() ?? 0
        self.init(w: width, h: rows.count)
        for (y, row) in rows.enumerated() {
            for (x, ch) in row.enumerated() where x < width { px[y * width + x] = ch }
        }
    }

    subscript(x: Int, y: Int) -> Character {
        get { (x >= 0 && y >= 0 && x < w && y < h) ? px[y * w + x] : "." }
        set { if x >= 0 && y >= 0 && x < w && y < h { px[y * w + x] = newValue } }
    }

    mutating func setRow(_ y: Int, _ row: String) {
        for x in 0..<w { self[x, y] = "." }
        for (x, ch) in row.enumerated() where x < w { self[x, y] = ch }
    }

    /// Rotated a quarter turn counter-clockwise (right side ends up on top).
    func rotatedCCW() -> Grid {
        var g = Grid(w: h, h: w)
        for y in 0..<h { for x in 0..<w { g[y, w - 1 - x] = self[x, y] } }
        return g
    }

    func filtered(_ keep: (Int, Int) -> Bool) -> Grid {
        var g = self
        for y in 0..<h { for x in 0..<w where !keep(x, y) { g[x, y] = "." } }
        return g
    }
}

// MARK: - Dinosaur (faces right, 24x24)

enum Sprites {
    static let size = 24

    static let dinoRows: [String] = [
        "........................",
        "........................",
        "............ooooooo.....",
        "...........ogggggggo....",
        "..........ogggggggggo...",
        ".........sogggggwkggo...",
        "........ssogggggwkgggo..",
        ".........sogggggggggggo.",
        "........ssoggggppgggggo.",
        ".........sogggggggggmgo.",
        "........ssogggggggoooo..",
        ".........soggggggo......",
        "..o.....sogggllgggo.....",
        "..oo...soggglllgggoo....",
        "..ogo.soggggllllggggo...",
        "..oggooggggglllgggdo....",
        "...odggggggglllggggo....",
        "....oddgggggglllgggo....",
        "......oddggggggggggo....",
        ".......oddggggggggo.....",
        "........oggo..oggo......",
        "........oggo..oggo......",
        ".......ooooo.ooooo......",
        "........................",
    ]

    static let dino: Grid = Grid(rows: dinoRows, w: size)

    static let dinoBlink: Grid = {
        var g = dino
        g[16, 5] = "g"; g[17, 5] = "g"
        g[16, 6] = "k"; g[17, 6] = "k"
        return g
    }()

    static let dinoWalk: Grid = {
        var g = dino
        g.setRow(20, "........oggo..oggo......")
        g.setRow(21, ".......oggo....oggo.....")
        g.setRow(22, "......oooo......oooo....")
        return g
    }()

    static let dinoTalk: Grid = {
        var g = dino
        g.setRow(9, ".........soggggggggmmmo.")
        g.setRow(10, "........ssogggggggommo..")
        return g
    }()

    static let dinoSleep: Grid = {
        var g = dinoBlink
        g[20, 9] = "g"
        return g
    }()

    static let dinoHappy: Grid = {
        var g = dino
        // ^ ^ eyes
        g[16, 5] = "k"; g[17, 5] = "g"
        g[16, 6] = "g"; g[17, 6] = "k"
        g[15, 6] = "k"
        g.setRow(9, ".........soggggggggmmmo.")
        return g
    }()

    // MARK: Growth accessories (positions match the right-facing dino)

    /// Paste `src` at (ox, oy); with `under`, only transparent pixels are filled (drawn behind the body).
    static func paste(_ src: Grid, into g: inout Grid, at ox: Int, _ oy: Int, under: Bool = false) {
        for y in 0..<src.h {
            for x in 0..<src.w where src[x, y] != "." {
                if under && g[ox + x, oy + y] != "." { continue }
                g[ox + x, oy + y] = src[x, y]
            }
        }
    }

    static let wing = Grid(rows: [
        "...oo..",
        "..oaao.",
        ".oaaaAo",
        "oaaaAAo",
        "oaaAAo.",
        ".oooo..",
    ])

    static let crown = Grid(rows: [
        "y.y.y",
        "yyhyy",
        "YYYYY",
    ])

    static func dressed(_ base: Grid, stage: Int) -> Grid {
        guard stage > 0 else { return base }
        var g = base
        if stage >= 2 { paste(wing, into: &g, at: 2, 7, under: true) }
        // scarf
        for x in 10...17 { g[x, 11] = "r" }
        g[16, 11] = "R"; g[17, 11] = "R"
        g[9, 12] = "r"; g[10, 12] = "R"
        g[8, 13] = "r"; g[9, 13] = "R"
        if stage >= 3 { paste(crown, into: &g, at: 13, 0) }
        return g
    }

    static let apple = Grid(rows: [
        "....nn..",
        "...n.gg.",
        ".oo.oo..",
        "orrorrro",
        "orwrrrro",
        "orrrrrro",
        "orrrrrro",
        ".orrrro.",
        "..oooo..",
    ])

    // MARK: Egg (procedural)

    static let eggSpots: [(Int, Int)] = [
        (9, 10), (10, 10), (9, 11), (14, 12), (15, 12), (15, 13), (14, 13),
        (8, 16), (9, 16), (9, 17), (13, 19), (14, 19), (14, 20), (16, 17),
    ]

    static func insideEgg(_ x: Int, _ y: Int) -> Bool {
        let cy = 15.0, ry = 8.6
        let dy = (Double(y) + 0.5 - cy) / ry
        let rx = 6.7 * (1.0 + 0.10 * dy)          // narrower on top, wider at the bottom
        let dx = (Double(x) + 0.5 - 12.0) / rx
        return dx * dx + dy * dy <= 1.0
    }

    static let egg: Grid = {
        var g = Grid(w: size, h: size)
        for y in 0..<size {
            for x in 0..<size where insideEgg(x, y) {
                let edge = !insideEgg(x - 1, y) || !insideEgg(x + 1, y) || !insideEgg(x, y - 1) || !insideEgg(x, y + 1)
                if edge { g[x, y] = "b"; continue }
                let shade = (Double(x) - 12) / 6.7 * 0.55 + (Double(y) - 15) / 8.6 * 0.45
                g[x, y] = shade > 0.38 ? "f" : "e"
            }
        }
        for (x, y) in eggSpots where g[x, y] == "e" || g[x, y] == "f" { g[x, y] = "c" }
        g[9, 8] = "w"; g[8, 9] = "w"; g[8, 10] = "w"
        return g
    }()

    /// y of the zig-zag split line for column x
    static func splitY(_ x: Int) -> Int { 13 + (x % 2 == 0 ? 0 : 1) }

    static func crackedEgg(_ level: Int) -> Grid {
        var g = egg
        guard level > 0 else { return g }
        let ranges = [12...15, 9...17, 5...19]
        let r = ranges[min(level, 3) - 1]
        for x in r where insideEgg(x, splitY(x)) { g[x, splitY(x)] = "x" }
        if level >= 2 { g[13, 11] = "x"; g[14, 12] = "x"; g[10, 15] = "x"; g[10, 16] = "x" }
        if level >= 3 { g[16, 15] = "x"; g[17, 16] = "x"; g[7, 12] = "x"; g[8, 12] = "x" }
        return g
    }

    static let eggTop: Grid = {
        var g = egg.filtered { x, y in y < splitY(x) }
        for x in 0..<size where g[x, splitY(x) - 1] != "." { g[x, splitY(x) - 1] = "b" }
        return g
    }()
    static let eggBottom: Grid = {
        var g = egg.filtered { x, y in y >= splitY(x) }
        for x in 0..<size where g[x, splitY(x)] != "." { g[x, splitY(x)] = "b" }
        return g
    }()
    static let eggBottomLeft: Grid = eggBottom.filtered { x, _ in x < 12 }
    static let eggBottomRight: Grid = eggBottom.filtered { x, _ in x >= 12 }

    // MARK: Small overlay glyphs

    static let z = Grid(rows: [
        "zzzzz",
        "...z.",
        "..z..",
        ".z...",
        "zzzzz",
    ])
    static let zSmall = Grid(rows: [
        "zzz",
        ".z.",
        "zzz",
    ])
    static let heart = Grid(rows: [
        ".hh.hh.",
        "hhhhhhh",
        "hhhhhhh",
        ".hhhhh.",
        "..hhh..",
        "...h...",
    ])
    static let bang = Grid(rows: [
        "oooo",
        "osso",
        "osso",
        "osso",
        "oooo",
        "osso",
        "oooo",
    ])
    static let dot = Grid(rows: [
        "oooo",
        "ozzo",
        "ozzo",
        "oooo",
    ])
    static let sparkle = Grid(rows: [
        "..y..",
        "..y..",
        "yyyyy",
        "..y..",
        "..y..",
    ])
}

// MARK: - Drawing helpers

struct Layer {
    var grid: Grid
    var x: Double          // canvas units
    var y: Double          // canvas units, y grows downward
    var flip: Bool = false
    var alpha: CGFloat = 1
}

func drawLayers(_ layers: [Layer], scale: CGFloat, in ctx: CGContext, canvasHeight: Int, flippedCoords: Bool) {
    ctx.setShouldAntialias(false)
    ctx.interpolationQuality = .none
    for layer in layers where layer.alpha > 0.01 {
        let g = layer.grid
        let ox = layer.x.rounded(), oy = layer.y.rounded()
        for y in 0..<g.h {
            for x in 0..<g.w {
                let ch = g[x, y]
                guard ch != ".", let color = Palette.colors[ch] else { continue }
                let gx = layer.flip ? (g.w - 1 - x) : x
                let ux = CGFloat(ox) + CGFloat(gx)
                var uy = CGFloat(oy) + CGFloat(y)
                if !flippedCoords { uy = CGFloat(canvasHeight) - 1 - uy }
                ctx.setFillColor(color.withAlphaComponent(color.alphaComponent * layer.alpha).cgColor)
                ctx.fill(CGRect(x: ux * scale, y: uy * scale, width: scale, height: scale))
            }
        }
    }
}

/// Renders layers into a PNG-ready bitmap (used for the app icon and the status-bar image).
func renderImage(_ layers: [Layer], canvasW: Int, canvasH: Int, scale: CGFloat, background: ((CGContext, CGRect) -> Void)? = nil) -> NSBitmapImageRep {
    let pw = Int(CGFloat(canvasW) * scale), ph = Int(CGFloat(canvasH) * scale)
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pw, pixelsHigh: ph, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                               colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.saveGraphicsState()
    let ctx = NSGraphicsContext(bitmapImageRep: rep)!
    NSGraphicsContext.current = ctx
    background?(ctx.cgContext, CGRect(x: 0, y: 0, width: pw, height: ph))
    drawLayers(layers, scale: scale, in: ctx.cgContext, canvasHeight: canvasH, flippedCoords: false)
    NSGraphicsContext.restoreGraphicsState()
    return rep
}

func statusBarImage() -> NSImage {
    let rep = renderImage([Layer(grid: Look.base, x: 0, y: 0)], canvasW: 24, canvasH: 24, scale: 2)
    let img = NSImage(size: NSSize(width: 20, height: 20))
    img.addRepresentation(rep)
    return img
}

func appIconRep(size: Int = 1024) -> NSBitmapImageRep {
    // 24-unit sprite centred on a 32-unit canvas
    let scale = CGFloat(size) / 32
    return renderImage([Layer(grid: Sprites.dino, x: 4, y: 3)], canvasW: 32, canvasH: 32, scale: scale) { ctx, rect in
        let inset = rect.insetBy(dx: rect.width * 0.06, dy: rect.height * 0.06)
        let path = CGPath(roundedRect: inset, cornerWidth: inset.width * 0.22, cornerHeight: inset.width * 0.22, transform: nil)
        ctx.addPath(path); ctx.clip()
        let colors = [hexColor(0x1E2A4A).cgColor, hexColor(0x3B2A5C).cgColor] as CFArray
        let grad = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(), colors: colors, locations: [0, 1])!
        ctx.drawLinearGradient(grad, start: CGPoint(x: 0, y: rect.height), end: CGPoint(x: rect.width, y: 0), options: [])
        ctx.setFillColor(hexColor(0x000000, 0.25).cgColor)
        ctx.fillEllipse(in: CGRect(x: rect.width * 0.22, y: rect.height * 0.08, width: rect.width * 0.56, height: rect.height * 0.08))
    }
}
