using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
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

    /// One-shot call to `claude -p` without tools (works in kid mode). `done` runs on the UI thread.
    public static void Generate(string description, byte[] image, SynchronizationContext ui, Action<CustomLook, string> done)
    {
        void Finish(CustomLook look, string err) => ui.Post(_ => done(look, err), null);
        var found = Brain.FindClaude();
        if (found == null) { Finish(null, "Claude Code(claude)를 찾을 수 없어요."); return; }

        var content = new JsonArray();
        if (image != null)
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = Convert.ToBase64String(image) },
            });
        string ask = string.IsNullOrWhiteSpace(description) ? "이 그림과 비슷한 모습으로 만들어 줘." : description;
        content.Add(new JsonObject { ["type"] = "text", ["text"] = $"이런 모습의 캐릭터를 그려 줘: {ask}\nJSON만 출력해." });
        var msg = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } };

        new Thread(() =>
        {
            try
            {
                var (exe, prefix) = found.Value;
                bool viaCmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
                var psi = new ProcessStartInfo
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
                    StandardInputEncoding = new UTF8Encoding(false),
                    WorkingDirectory = Path.GetTempPath(),
                };
                if (viaCmd) { psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe"; psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(exe); }
                else psi.FileName = exe;
                foreach (var a in prefix) psi.ArgumentList.Add(a);
                foreach (var a in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--tools", "", "--append-system-prompt" })
                    psi.ArgumentList.Add(a);
                psi.ArgumentList.Add(viaCmd ? Prompt.Replace("\r", "").Replace("\n", " ") : Prompt);

                using var p = Process.Start(psi);
                var errTask = p.StandardError.ReadToEndAsync();
                p.StandardInput.NewLine = "\n";
                p.StandardInput.WriteLine(msg.ToJsonString());
                p.StandardInput.Close();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(180_000)) { try { p.Kill(true); } catch { } }
                string output = outTask.Wait(5000) ? outTask.Result : "";
                string err = errTask.Wait(2000) ? errTask.Result : "";

                string reply = "";
                foreach (var line in output.Split('\n'))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JsonNode o; try { o = JsonNode.Parse(line); } catch { continue; }
                    string type = (string)o?["type"];
                    if (type == "result" && o["result"] is JsonValue r) reply = r.ToString();
                    else if (type == "assistant" && reply.Length == 0 && o["message"]?["content"] is JsonArray c)
                        reply += string.Concat(c.Select(x => (string)x?["text"] ?? ""));
                }
                var look = Parse(reply);
                if (look != null) Finish(look, null);
                else
                {
                    string why = reply.Length == 0 ? (err.Length > 300 ? err[^300..] : err) : "그림 형식이 맞지 않았어요.";
                    Finish(null, string.IsNullOrWhiteSpace(why) ? "응답이 없었어요." : why.Trim());
                }
            }
            catch (Exception ex) { Finish(null, ex.Message); }
        }) { IsBackground = true }.Start();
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
