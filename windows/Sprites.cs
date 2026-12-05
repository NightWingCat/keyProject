using System.Drawing;

namespace DinoPet;

// Pixel art ported 1:1 from the macOS version (Sources/Sprites.swift).
public static class Palette
{
    static Color H(int v) => Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
    public static readonly Dictionary<char, Color> Colors = new()
    {
        ['o'] = H(0x1B3A1F), ['g'] = H(0x6CC24A), ['d'] = H(0x3F8F35), ['l'] = H(0xD7F0A0),
        ['w'] = H(0xFFFFFF), ['k'] = H(0x151515), ['p'] = H(0xFF9FB0), ['s'] = H(0xFFB43B),
        ['m'] = H(0x7A2E2E), ['b'] = H(0x5A4632), ['e'] = H(0xFFF3D6), ['f'] = H(0xE3CDA0),
        ['c'] = H(0x7BC96F), ['x'] = H(0x3A2A1A), ['y'] = H(0xFFF27A), ['h'] = H(0xFF5A7A),
        ['z'] = H(0xBFD7FF), ['r'] = H(0xE8453C), ['R'] = H(0xA82A24), ['a'] = H(0x8FE3E0),
        ['A'] = H(0x4FB3B0), ['Y'] = H(0xC98A12), ['n'] = H(0x6B4A2B),
        // extra colours for custom looks drawn by the AI (Designer)
        ['B'] = H(0x3B82F6), ['U'] = H(0x93C5FD), ['N'] = H(0x1E3A8A), ['C'] = H(0x22D3EE), ['E'] = H(0x10B981),
        ['P'] = H(0x8B5CF6), ['V'] = H(0xD8B4FE), ['M'] = H(0xEC4899), ['I'] = H(0xFBCFE8), ['O'] = H(0xF97316),
        ['S'] = H(0xFDE68A), ['T'] = H(0xD2A679), ['W'] = H(0x8B5A2B), ['G'] = H(0x9CA3AF), ['D'] = H(0x4B5563),
    };
}

public sealed class Grid
{
    public readonly int W, H;
    readonly char[] px;

    public Grid(int w, int h, char fill = '.') { W = w; H = h; px = Enumerable.Repeat(fill, w * h).ToArray(); }

    public Grid(string[] rows, int? w = null) : this(w ?? rows.Max(r => r.Length), rows.Length)
    {
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length && x < W; x++) px[y * W + x] = rows[y][x];
    }

    Grid(Grid o) { W = o.W; H = o.H; px = (char[])o.px.Clone(); }
    public Grid Clone() => new(this);

    public char this[int x, int y]
    {
        get => x >= 0 && y >= 0 && x < W && y < H ? px[y * W + x] : '.';
        set { if (x >= 0 && y >= 0 && x < W && y < H) px[y * W + x] = value; }
    }

    public void SetRow(int y, string row)
    {
        for (int x = 0; x < W; x++) this[x, y] = '.';
        for (int x = 0; x < row.Length && x < W; x++) this[x, y] = row[x];
    }

    /// Quarter turn counter-clockwise (right side ends up on top).
    public Grid RotatedCCW()
    {
        var g = new Grid(H, W);
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) g[y, W - 1 - x] = this[x, y];
        return g;
    }

    public Grid Filtered(Func<int, int, bool> keep)
    {
        var g = Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (!keep(x, y)) g[x, y] = '.';
        return g;
    }
}

public static class Sprites
{
    public const int Size = 24;

    static readonly string[] DinoRows =
    {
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
    };

    public static readonly Grid Dino = new(DinoRows, Size);

    public static readonly Grid DinoBlink = Make(Dino, g => { g[16, 5] = 'g'; g[17, 5] = 'g'; g[16, 6] = 'k'; g[17, 6] = 'k'; });
    public static readonly Grid DinoWalk = Make(Dino, g =>
    {
        g.SetRow(20, "........oggo..oggo......");
        g.SetRow(21, ".......oggo....oggo.....");
        g.SetRow(22, "......oooo......oooo....");
    });
    public static readonly Grid DinoTalk = Make(Dino, g =>
    {
        g.SetRow(9, ".........soggggggggmmmo.");
        g.SetRow(10, "........ssogggggggommo..");
    });
    public static readonly Grid DinoSleep = Make(DinoBlink, g => g[20, 9] = 'g');
    public static readonly Grid DinoHappy = Make(Dino, g =>
    {
        g[16, 5] = 'k'; g[17, 5] = 'g';
        g[16, 6] = 'g'; g[17, 6] = 'k';
        g[15, 6] = 'k';
        g.SetRow(9, ".........soggggggggmmmo.");
    });

    static Grid Make(Grid src, Action<Grid> edit) { var g = src.Clone(); edit(g); return g; }

    public static void Paste(Grid src, Grid into, int ox, int oy, bool under = false)
    {
        for (int y = 0; y < src.H; y++)
            for (int x = 0; x < src.W; x++)
            {
                if (src[x, y] == '.') continue;
                if (under && into[ox + x, oy + y] != '.') continue;
                into[ox + x, oy + y] = src[x, y];
            }
    }

    static readonly Grid Wing = new(new[] { "...oo..", "..oaao.", ".oaaaAo", "oaaaAAo", "oaaAAo.", ".oooo.." });
    static readonly Grid Crown = new(new[] { "y.y.y", "yyhyy", "YYYYY" });

    public static Grid Dressed(Grid baseGrid, int stage)
    {
        if (stage <= 0) return baseGrid;
        var g = baseGrid.Clone();
        if (stage >= 2) Paste(Wing, g, 2, 7, under: true);
        for (int x = 10; x <= 17; x++) g[x, 11] = 'r';
        g[16, 11] = 'R'; g[17, 11] = 'R';
        g[9, 12] = 'r'; g[10, 12] = 'R';
        g[8, 13] = 'r'; g[9, 13] = 'R';
        if (stage >= 3) Paste(Crown, g, 13, 0);
        return g;
    }

    public static readonly Grid Apple = new(new[]
    {
        "....nn..", "...n.gg.", ".oo.oo..", "orrorrro", "orwrrrro",
        "orrrrrro", "orrrrrro", ".orrrro.", "..oooo..",
    });

    // Egg (procedural)
    static readonly (int, int)[] EggSpots =
    {
        (9, 10), (10, 10), (9, 11), (14, 12), (15, 12), (15, 13), (14, 13),
        (8, 16), (9, 16), (9, 17), (13, 19), (14, 19), (14, 20), (16, 17),
    };

    static bool InsideEgg(int x, int y)
    {
        double cy = 15.0, ry = 8.6;
        double dy = (y + 0.5 - cy) / ry;
        double rx = 6.7 * (1.0 + 0.10 * dy);
        double dx = (x + 0.5 - 12.0) / rx;
        return dx * dx + dy * dy <= 1.0;
    }

    public static readonly Grid Egg = BuildEgg();
    static Grid BuildEgg()
    {
        var g = new Grid(Size, Size);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                if (!InsideEgg(x, y)) continue;
                bool edge = !InsideEgg(x - 1, y) || !InsideEgg(x + 1, y) || !InsideEgg(x, y - 1) || !InsideEgg(x, y + 1);
                if (edge) { g[x, y] = 'b'; continue; }
                double shade = (x - 12) / 6.7 * 0.55 + (y - 15) / 8.6 * 0.45;
                g[x, y] = shade > 0.38 ? 'f' : 'e';
            }
        foreach (var (x, y) in EggSpots) if (g[x, y] == 'e' || g[x, y] == 'f') g[x, y] = 'c';
        g[9, 8] = 'w'; g[8, 9] = 'w'; g[8, 10] = 'w';
        return g;
    }

    static int SplitY(int x) => 13 + (x % 2 == 0 ? 0 : 1);

    public static Grid CrackedEgg(int level)
    {
        var g = Egg.Clone();
        if (level <= 0) return g;
        var ranges = new[] { (12, 15), (9, 17), (5, 19) };
        var (a, b) = ranges[Math.Min(level, 3) - 1];
        for (int x = a; x <= b; x++) if (InsideEgg(x, SplitY(x))) g[x, SplitY(x)] = 'x';
        if (level >= 2) { g[13, 11] = 'x'; g[14, 12] = 'x'; g[10, 15] = 'x'; g[10, 16] = 'x'; }
        if (level >= 3) { g[16, 15] = 'x'; g[17, 16] = 'x'; g[7, 12] = 'x'; g[8, 12] = 'x'; }
        return g;
    }

    public static readonly Grid EggTop = Make(Egg.Filtered((x, y) => y < SplitY(x)), g =>
    {
        for (int x = 0; x < Size; x++) if (g[x, SplitY(x) - 1] != '.') g[x, SplitY(x) - 1] = 'b';
    });
    public static readonly Grid EggBottom = Make(Egg.Filtered((x, y) => y >= SplitY(x)), g =>
    {
        for (int x = 0; x < Size; x++) if (g[x, SplitY(x)] != '.') g[x, SplitY(x)] = 'b';
    });
    public static readonly Grid EggBottomLeft = EggBottom.Filtered((x, _) => x < 12);
    public static readonly Grid EggBottomRight = EggBottom.Filtered((x, _) => x >= 12);

    // Overlay glyphs
    public static readonly Grid Z = new(new[] { "zzzzz", "...z.", "..z..", ".z...", "zzzzz" });
    public static readonly Grid ZSmall = new(new[] { "zzz", ".z.", "zzz" });
    public static readonly Grid Heart = new(new[] { ".hh.hh.", "hhhhhhh", "hhhhhhh", ".hhhhh.", "..hhh..", "...h..." });
    public static readonly Grid Bang = new(new[] { "oooo", "osso", "osso", "osso", "oooo", "osso", "oooo" });
    public static readonly Grid Dot = new(new[] { "oooo", "ozzo", "ozzo", "oooo" });
    public static readonly Grid Sparkle = new(new[] { "..y..", "..y..", "yyyyy", "..y..", "..y.." });
}

public record struct Layer(Grid Grid, double X, double Y, bool Flip = false, double Alpha = 1);

public static class Sprite
{
    /// Draws layers onto a transparent bitmap, one `scale`-sized square per pixel.
    public static Bitmap RenderLayers(IEnumerable<Layer> layers, int canvasW, int canvasH, int scale, Color? background = null)
    {
        var bmp = new Bitmap(canvasW * scale, canvasH * scale, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var gr = Graphics.FromImage(bmp);
        gr.Clear(background ?? Color.Transparent);
        gr.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
        gr.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        foreach (var layer in layers)
        {
            if (layer.Alpha <= 0.01) continue;
            var g = layer.Grid;
            int ox = (int)Math.Round(layer.X), oy = (int)Math.Round(layer.Y);
            for (int y = 0; y < g.H; y++)
                for (int x = 0; x < g.W; x++)
                {
                    char ch = g[x, y];
                    if (ch == '.' || !Palette.Colors.TryGetValue(ch, out var c)) continue;
                    int gx = layer.Flip ? g.W - 1 - x : x;
                    var col = layer.Alpha >= 0.999 ? c : Color.FromArgb((int)(255 * layer.Alpha), c);
                    using var br = new SolidBrush(col);
                    gr.FillRectangle(br, (ox + gx) * scale, (oy + y) * scale, scale, scale);
                }
        }
        return bmp;
    }

    public static Icon DinoIcon(int px = 32)
    {
        int scale = Math.Max(1, px / 24);
        using var bmp = RenderLayers(new[] { new Layer(Look.Base, 0, 0) }, 24, 24, scale);
        return Icon.FromHandle(bmp.GetHicon());
    }
}
