using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace DinoPet;

/// Same JSON keys as macOS: preset, traits, formal, facts, lastNoteDay, turnsSinceTune.
public sealed class PersonalityState
{
    public string Preset { get; set; } = "buddy";
    public Dictionary<string, double> Traits { get; set; } = new(Personality.Get("buddy").Traits);
    public bool Formal { get; set; }
    public List<string> Facts { get; set; } = new();
    public string LastNoteDay { get; set; } = "";
    public int TurnsSinceTune { get; set; }

    public PersonalityState Clone() => new()
    {
        Preset = Preset, Traits = new(Traits), Formal = Formal, Facts = new(Facts), LastNoteDay = LastNoteDay, TurnsSinceTune = TurnsSinceTune,
    };
}

/// Personality: 5 presets expressed as trait values (0…1), fine-tuned over time by the connected AI.
/// The AI judges what to change (Tune); the app only validates and applies.
public static class Personality
{
    public sealed record Preset(string Id, string Label, string How, Dictionary<string, double> Traits, string Activity);
    public static readonly string[] TraitKeys = { "warmth", "playfulness", "energy", "verbosity", "curiosity", "emoji" };

    static Dictionary<string, double> T(double w, double p, double e, double v, double c, double m) => new()
    {
        ["warmth"] = w, ["playfulness"] = p, ["energy"] = e, ["verbosity"] = v, ["curiosity"] = c, ["emoji"] = m,
    };

    public static readonly Preset[] Presets =
    {
        new("buddy", "🤗 다정한 단짝", "공감을 먼저 하고, 안부를 묻고 작은 것도 칭찬해.", T(0.9, 0.4, 0.5, 0.4, 0.5, 0.3), "normal"),
        new("prankster", "😜 장난꾸러기", "말장난과 가벼운 농담을 좋아해. 하지만 중요하거나 속상한 얘기에선 장난을 멈춰.", T(0.6, 0.9, 0.7, 0.3, 0.5, 0.6), "lively"),
        new("advisor", "🍵 차분한 조언자", "침착하게 정리해 주고, 고를 수 있는 선택지를 제안해.", T(0.7, 0.2, 0.3, 0.5, 0.4, 0.1), "calm"),
        new("cheer", "📣 열정 응원단", "시작하는 걸 북돋아 주고, 해낸 일은 크게 축하해.", T(0.8, 0.5, 0.9, 0.4, 0.4, 0.5), "lively"),
        new("explorer", "🔭 호기심 탐험가", "친구에게 궁금한 걸 묻고, 새로운 걸 같이 해 보자고 제안해.", T(0.7, 0.5, 0.6, 0.5, 0.9, 0.3), "normal"),
    };

    public static Preset Get(string id) => Presets.FirstOrDefault(p => p.Id == id) ?? Presets[0];
    public static string ShortLabel(Preset p) => p.Label[(p.Label.IndexOf(' ') + 1)..];

    public static PersonalityState State
    {
        get => Store.Shared.State.Personality ??= new PersonalityState();
        set => Store.Shared.Update(s => s.Personality = value);
    }

    // MARK: Prompt

    /// Friend-like tone rules + the current traits turned into concrete style guidance + remembered facts.
    public static string PromptSection(PersonalityState p = null)
    {
        p ??= State;
        var pr = Get(p.Preset);
        double V(string k) => p.Traits.TryGetValue(k, out var x) ? x : pr.Traits.GetValueOrDefault(k, 0.5);
        var style = new List<string>
        {
            V("verbosity") < 0.3 ? "한 번에 1~2문장으로 아주 짧게 말해." : V("verbosity") < 0.6 ? "한 번에 2~3문장 정도로 말해." : "필요하면 3~4문장까지 말해도 돼.",
            V("playfulness") > 0.7 ? "말장난과 가벼운 농담을 자주 섞어 (심각한 얘기엔 멈춰)." : V("playfulness") > 0.4 ? "가끔 가벼운 농담을 해." : "농담은 거의 하지 마.",
            V("energy") > 0.7 ? "신나고 활기찬 말투로, 느낌표도 괜찮아." : V("energy") < 0.4 ? "차분하고 느긋한 말투로." : "밝고 편안한 말투로.",
            V("warmth") > 0.75 ? "공감과 칭찬을 먼저 해." : "담백하게 말하되 필요할 땐 공감해.",
            V("curiosity") > 0.7 ? "자주 질문을 되돌려 주고, 새로운 걸 같이 해 보자고 제안해." : V("curiosity") < 0.4 ? "질문은 꼭 필요할 때만 해." : "가끔 친구에게 질문을 되돌려 줘.",
            V("emoji") > 0.5 ? "이모지는 한 번에 1~2개까지 써도 돼." : V("emoji") > 0.2 ? "이모지는 가끔 하나만." : "이모지는 쓰지 마.",
            p.Formal ? "존댓말(해요체)로 말해." : "반말로 말해.",
        };
        var sb = new StringBuilder();
        sb.Append("\n\n성격과 말투 (안전 규칙이 항상 먼저야)\n");
        sb.Append($"- 너는 친구이자 파트너야. 기계처럼 말하지 마. 성격: {ShortLabel(pr)} — {pr.How}\n");
        foreach (var x in style) sb.Append("- ").Append(x).Append('\n');
        sb.Append("- 좌표, 픽셀, 창 번호, PID, 명령어, 파일 경로, 에러 원문 같은 기술 정보는 대화에 꺼내지 마. 일상 말로 바꿔 말해. 예: \"(812,430) 클릭\" 대신 \"저장 버튼 눌러 볼게!\"\n");
        sb.Append("- 도구를 쓰기 전 한 줄 설명도 친구 말투로 (\"음악 앱 켜 줄게~\"), 결과도 (\"다 했어! 바탕화면에 폴더 만들어 뒀어\").");
        if (p.Facts.Count > 0)
            sb.Append("\n- 네가 기억하는 친구 이야기 (자연스럽게만 활용해, 일일이 말하지 마):\n").Append(string.Join("\n", p.Facts.Select(f => "  · " + f)));
        return sb.ToString();
    }

    // MARK: Tuning (validated)

    public const string TunePrompt = """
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
    """;

    public sealed record TuneResult(PersonalityState State, bool Changed, string Reason);

    static readonly string[] Sensitive = { "비밀번호", "패스워드", "password", "주소", "전화", "휴대폰", "핸드폰", "번호", "주민", "계좌", "카드", "학교", "@" };
    public static bool IsSensitive(string fact)
    {
        var l = fact.ToLowerInvariant();
        if (Sensitive.Any(l.Contains)) return true;
        int run = 0;
        foreach (var ch in l) { if (char.IsDigit(ch)) { if (++run >= 6) return true; } else if (ch != '-' && ch != ' ') run = 0; }
        return false;
    }

    static double? Num(JsonNode n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out decimal m)) return (double)m;
        return null;
    }

    /// Applies the AI's JSON to `p` with the app's limits. Returns null for anything malformed.
    public static TuneResult Apply(JsonObject obj, PersonalityState p)
    {
        if (obj?["deltas"] is not JsonObject deltas) return null;
        bool explicitReq = obj["explicit"] is JsonValue ev && ev.TryGetValue(out bool eb) && eb;
        double step = explicitReq ? 0.2 : 0.05;
        var b = Get(p.Preset).Traits;
        var o = p.Clone();
        bool changed = false;
        foreach (var k in TraitKeys)
        {
            if (Num(deltas[k]) is not double d || double.IsNaN(d) || double.IsInfinity(d) || d == 0) continue;
            double cur = p.Traits.TryGetValue(k, out var c) ? c : b.GetValueOrDefault(k, 0.5);
            double nv = Math.Clamp(cur + Math.Clamp(d, -step, step), 0, 1);
            if (!explicitReq && b.TryGetValue(k, out var bv)) nv = Math.Clamp(nv, bv - 0.3, bv + 0.3);   // implicit drift stays near the preset
            if (Math.Abs(nv - cur) > 0.0001) { o.Traits[k] = Math.Round(nv, 3); changed = true; }
        }
        if (explicitReq && obj["formal"] is JsonValue fv && fv.TryGetValue(out bool f) && f != p.Formal) { o.Formal = f; changed = true; }
        if (obj["facts"] is JsonArray facts)
        {
            var seen = new HashSet<string>();
            o.Facts = facts.Select(x => (x as JsonValue)?.TryGetValue(out string str) == true ? str.Trim() : "")
                .Select(x => x.Length > 60 ? x[..60] : x)
                .Where(x => x.Length > 0 && !IsSensitive(x) && seen.Add(x)).Take(20).ToList();
        }
        string reason = ((obj["reason"] as JsonValue)?.ToString() ?? "").Trim();
        if (reason.Length > 80) reason = reason[..80];
        return new TuneResult(o, changed, reason);
    }

    public static TuneResult Parse(string text, PersonalityState current)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try { return Apply(JsonNode.Parse(text[a..(b + 1)]) as JsonObject, current); } catch { return null; }
    }

    /// Asks the AI (no tools) to look at the recent conversation and suggest small adjustments.
    public static void Tune(List<string> recent, bool kidMode, SynchronizationContext ui, Action<TuneResult> done)
    {
        var p = State;
        string traits = string.Join(", ", TraitKeys.Select(k => $"{k}={p.Traits.GetValueOrDefault(k, 0.5):0.00}"));
        string text = $"""
        {(kidMode ? "[어린이 모드]" : "[보호자/일반 모드]")}
        현재 성격: {Get(p.Preset).Label} · {traits} · {(p.Formal ? "존댓말" : "반말")}
        지금 기억 중인 이야기: {(p.Facts.Count == 0 ? "(없음)" : string.Join(" / ", p.Facts))}

        최근 대화:
        {string.Join("\n", recent.TakeLast(24))}

        JSON만 출력해.
        """;
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
        OneShot.Run(TunePrompt, content, ui, (reply, _) => done(reply == null ? null : Parse(reply, State)));
    }
}

/// A single tool-less `claude -p` request (works in kid mode). Used by Designer and Personality.
public static class OneShot
{
    public static void Run(string system, JsonArray content, SynchronizationContext ui, Action<string, string> done, int timeoutMs = 180_000,
                           string[] tools = null)
    {
        void Finish(string r, string e) => ui.Post(_ => done(r, e), null);
        if (Adapter.Active is AdapterConfig ad)
        {
            if (tools != null && tools.Length > 0) { Finish(null, "웹에서 찾아보기는 Claude에 연결했을 때만 돼요."); return; }
            var (text, images) = Adapter.Split(content);
            if (images.Count > 0 && !ad.SupportsImages) { Finish(null, $"연결된 AI({ad.Name})는 그림을 볼 수 없어요. 글로 설명해 줘!"); return; }
            var req = Adapter.Request(system, new[] { ("user", text) }, images, system.Contains("JSON"));
            Adapter.Run(ad, req, ui, (r, e, _) => done(r, e), Math.Min(timeoutMs, Adapter.TimeoutMs));
            return;
        }
        var found = Brain.FindClaude();
        if (found == null) { Finish(null, "Claude Code(claude)를 찾을 수 없어요."); return; }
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
                string toolList = tools == null ? "" : string.Join(",", tools);
                foreach (var a in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--tools", toolList })
                    psi.ArgumentList.Add(a);
                if (toolList.Length > 0) { psi.ArgumentList.Add("--allowedTools"); psi.ArgumentList.Add(toolList); }   // already approved on a card
                psi.ArgumentList.Add("--append-system-prompt");
                psi.ArgumentList.Add(viaCmd ? system.Replace("\r", "").Replace("\n", " ") : system);

                using var p = Process.Start(psi);
                var errTask = p.StandardError.ReadToEndAsync();
                p.StandardInput.NewLine = "\n";
                p.StandardInput.WriteLine(msg.ToJsonString());
                p.StandardInput.Close();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } }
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
                if (reply.Length > 0) Finish(reply, null);
                else Finish(null, string.IsNullOrWhiteSpace(err) ? "응답이 없었어요." : (err.Length > 300 ? err[^300..] : err).Trim());
            }
            catch (Exception ex) { Finish(null, ex.Message); }
        }) { IsBackground = true }.Start();
    }
}
