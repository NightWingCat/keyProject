using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace DinoPet;

/// The frames the pet is drawn with: the built-in dinosaur, or a custom look (or a preview of one).
public static class Look
{
    static CustomLook preview;
    public static CustomLook Preview { get => preview; set { preview = value; Refresh(); } }
    public static CustomLook Active => preview ?? Store.Shared.State.CustomLook;

    public static Grid Base { get; private set; } = Sprites.Dino;
    public static Grid Blink { get; private set; } = Sprites.DinoBlink;
    public static Grid Walk { get; private set; } = Sprites.DinoWalk;
    public static Grid Talk { get; private set; } = Sprites.DinoTalk;
    public static Grid Sleep { get; private set; } = Sprites.DinoSleep;
    public static Grid Happy { get; private set; } = Sprites.DinoHappy;

    public static void Refresh()
    {
        var c = Active;
        if (c != null && Designer.IsValidLook(c))
        {
            Base = new Grid(c.Base.ToArray(), Sprites.Size);
            Blink = new Grid(c.Blink.ToArray(), Sprites.Size);
            Walk = new Grid(c.Walk.ToArray(), Sprites.Size);
            Talk = new Grid(c.Talk.ToArray(), Sprites.Size);
            Sleep = Blink;
            Happy = Base;
        }
        else
        {
            Base = Sprites.Dino; Blink = Sprites.DinoBlink; Walk = Sprites.DinoWalk;
            Talk = Sprites.DinoTalk; Sleep = Sprites.DinoSleep; Happy = Sprites.DinoHappy;
        }
    }

    /// Growth decorations (scarf, wings, crown) unless turned off in the menu.
    public static Grid Dressed(Grid g, int stage) => Store.Shared.State.ShowDecor ? Sprites.Dressed(g, stage) : g;
}

/// Asks the connected AI (Claude Code, no tools) to draw a new look as JSON. The app only
/// validates, previews and saves what comes back — nothing is drawn by hand-written rules.
public static class Designer
{
    const int Size = 24;
    static bool Allowed(char c) => c == '.' || Palette.Colors.ContainsKey(c);

    public const string Prompt = """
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
    """;

    // The AI is sometimes off by a pixel or two: pad/trim up to 2 rows or columns, reject anything worse.
    static List<string> Frame(JsonNode node)
    {
        if (node is not JsonArray arr) return null;
        var rows = new List<string>();
        foreach (var r in arr) { if (r is JsonValue v && v.TryGetValue(out string str)) rows.Add(str); else return null; }
        if (Math.Abs(rows.Count - Size) > 2) return null;
        while (rows.Count > Size) { if (rows[^1].All(c => c == '.')) rows.RemoveAt(rows.Count - 1); else rows.RemoveAt(0); }
        while (rows.Count < Size) rows.Insert(0, new string('.', Size));
        var output = new List<string>();
        foreach (var r in rows)
        {
            var runes = r.EnumerateRunes().ToList();
            if (Math.Abs(runes.Count - Size) > 2 || runes.Any(x => x.Value > 0xFFFF || !Allowed((char)x.Value))) return null;
            output.Add(r.Length >= Size ? r[..Size] : r + new string('.', Size - r.Length));
        }
        return output;
    }

    /// Checks size, characters and that the figure is not (almost) empty. Missing frames fall back to `base`.
    public static CustomLook Validate(JsonObject obj)
    {
        var b = Frame(obj?["base"]);
        if (b == null || b.Sum(r => r.Count(c => c != '.')) < 40) return null;
        string name = (obj["name"] as JsonValue)?.ToString()?.Trim();
        if (string.IsNullOrEmpty(name)) name = "새 친구";
        if (name.Length > 20) name = name[..20];
        return new CustomLook
        {
            Name = name, Base = b,
            Blink = Frame(obj["blink"]) ?? b, Walk = Frame(obj["walk"]) ?? b, Talk = Frame(obj["talk"]) ?? b,
        };
    }

    public static bool IsValidLook(CustomLook c) =>
        c != null && new[] { c.Base, c.Blink, c.Walk, c.Talk }.All(f => f != null && f.Count == Size && f.All(r => r.Length == Size && r.All(Allowed)));

    /// Finds the JSON object in the model's reply and validates it.
    public static CustomLook Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try { return Validate(JsonNode.Parse(text[a..(b + 1)]) as JsonObject); } catch { return null; }
    }

    /// Image → PNG, at most 512 px on the long side (keeps the request small).
    public static byte[] PngData(Image img)
    {
        double k = Math.Min(1.0, 512.0 / Math.Max(img.Width, img.Height));
        int w = Math.Max(1, (int)(img.Width * k)), h = Math.Max(1, (int)(img.Height * k));
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, 0, 0, w, h);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public static byte[] PngDataFromFile(string path)
    {
        try { using var img = Image.FromFile(path); return PngData(img); } catch { return null; }
    }

    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    public enum Kind { Look, NeedReference, Failed }
    /// Look (+ note), a reference request (Query), or a friendly failure (Friendly; Detail only behind "자세히 보기").
    public sealed record Outcome(Kind Kind, CustomLook Look = null, string Note = "", string Query = "",
                                 string Friendly = "", string Detail = "", bool Auth = false);

    public static Outcome Read(string reply, string error, bool referenceAllowed)
    {
        if (reply == null)
        {
            string e = error ?? "", l = e.ToLowerInvariant();
            if (l.Contains("limit") || l.Contains("quota") || l.Contains("usage") || l.Contains("429"))
                return new(Kind.Failed, Friendly: "AI 사용량이 다 찼나 봐. 나중에 다시 그려 보자!", Detail: e);
            if (AIConnect.IsAuthError(e)) return new(Kind.Failed, Friendly: "AI 친구 연결이 끊겼나 봐. 다시 연결해 줄래?", Detail: e, Auth: true);
            if (e.Contains("응답이 없") || e.Length == 0) return new(Kind.Failed, Friendly: "AI가 대답을 안 해 줬어. 조금 있다가 다시 해 볼까?", Detail: e);
            return new(Kind.Failed, Friendly: "지금은 그림을 못 그렸어. 다시 해 볼까?", Detail: e);
        }
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a >= 0 && b > a)
        {
            JsonObject obj = null;
            try { obj = JsonNode.Parse(reply[a..(b + 1)]) as JsonObject; } catch { }
            if (obj != null)
            {
                if (obj["needReference"] is JsonValue qv && obj["base"] == null)
                {
                    string q = qv.ToString().Trim();
                    if (q.Length > 40) q = q[..40];
                    if (referenceAllowed && q.Length > 0) return new(Kind.NeedReference, Query: q);
                    return new(Kind.Failed, Friendly: "그건 생김새를 잘 몰라서 못 그렸어. 조금 더 자세히 말해 줄래?", Detail: "needReference: " + q);
                }
                if (Validate(obj) is CustomLook look)
                {
                    string note = ((obj["note"] as JsonValue)?.ToString() ?? "").Trim();
                    if (note.Length > 120) note = note[..120];
                    return new(Kind.Look, look, note);
                }
            }
        }
        return new(Kind.Failed, Friendly: "그림 모양이 조금 틀어졌어. 다시 그려 볼까?", Detail: reply.Length > 300 ? reply[..300] : reply);
    }

    public const string LookUpPrompt = "너는 그림 참고 자료를 찾는 도우미야. 웹 검색으로 주어진 실제 사물·동물의 일반적인 생김새(모양, 대표 색, 눈에 띄는 특징)를 찾아 한국어로 5줄 이내로 요약해. 이름 있는 캐릭터·작품·브랜드라면 찾지 말고 SKIP 한 단어만 출력해. 링크나 출처는 쓰지 마.";

    /// Looks up the general appearance of a real thing or animal with the AI's web tools (approved on a card first).
    public static void LookUp(string query, SynchronizationContext ui, Action<string> done)
    {
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "찾을 것: " + query } };
        OneShot.Run(LookUpPrompt, content, ui, (reply, _) =>
        {
            string r = (reply ?? "").Trim();
            done(r.Length == 0 || r.ToUpperInvariant().StartsWith("SKIP") ? null : (r.Length > 600 ? r[..600] : r));
        }, tools: new[] { "WebSearch", "WebFetch" });
    }

    /// Too busy for a 24×24 icon? (more than 8 colours, or many lone single pixels)
    public static bool TooComplex(IList<string> rows)
    {
        var g = new Grid(rows.ToArray(), Sprites.Size);
        var colors = new HashSet<char>();
        int lone = 0;
        for (int y = 0; y < g.H; y++)
            for (int x = 0; x < g.W; x++)
            {
                char c = g[x, y];
                if (c == '.') continue;
                colors.Add(c);
                if (g[x - 1, y] != c && g[x + 1, y] != c && g[x, y - 1] != c && g[x, y + 1] != c && c != 'o' && c != 'k') lone++;
            }
        return colors.Count > 8 || lone > 12;
    }

    public const string SimplerAsk = "\n방금 그림은 너무 복잡했어. 외곽선 포함 6색 이하, 1칸짜리 잡점 없이, 큰 특징 2~3개만 남겨서 더 단순하게 다시 그려 줘.";

    /// One-shot call to the AI without tools (works in kid mode). `done` runs on the UI thread.
    public static void Generate(string description, byte[] image, SynchronizationContext ui, Action<Outcome> done,
                                bool referenceAllowed = false, string reference = null)
    {
        var content = new JsonArray();
        if (image != null)
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = Convert.ToBase64String(image) },
            });
        string ask = string.IsNullOrWhiteSpace(description) ? "이 그림과 비슷한 모습으로 만들어 줘." : description;
        if (reference != null) ask += "\n\n참고한 생김새 (웹에서 찾은 일반 정보):\n" + reference;
        if (referenceAllowed && reference == null) ask += "\n[웹 참고 가능]";
        content.Add(new JsonObject { ["type"] = "text", ["text"] = $"이런 모습의 캐릭터를 그려 줘: {ask}\nJSON만 출력해." });
        OneShot.Run(Prompt, content, ui, (reply, error) =>
        {
            var o = Read(reply, error, referenceAllowed && reference == null);
            // one automatic "simpler, please" round when the drawing is too busy for a tiny icon
            if (o.Kind == Kind.Look && TooComplex(o.Look.Base) && !(description ?? "").EndsWith(SimplerAsk))
            {
                Generate((description ?? "") + SimplerAsk, image, ui, second => done(second.Kind == Kind.Look ? second : o), false, reference);
                return;
            }
            done(o);
        });
    }

    /// "고양이 모습으로 바꿔 줘", "로봇으로 변신해" …
    public static bool IsRequest(string text)
    {
        if (text.Contains("변신")) return true;
        bool what = new[] { "외형", "모습", "모양", "생김새" }.Any(text.Contains);
        bool change = new[] { "바꿔", "바꾸", "바뀌", "만들어", "그려" }.Any(text.Contains);
        return what && change;
    }
}
