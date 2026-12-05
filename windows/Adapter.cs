using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DinoPet;

/// External-AI adapter (spec v1, same as the macOS app). Claude Code stays the default AI. A user who uses another AI
/// pastes our prompt into that AI; it writes `<state>\adapter\adapter.json` (+ an optional wrapper script) that runs its own CLI.
/// The app asks once per file content (hash) before using it. Chat, personality tuning and drawing work through it;
/// computer control (tools) stays Claude-only. Replies are only ever treated as conversation text.
public sealed record AdapterConfig(string Name, string Command, List<string> Args, bool SupportsImages)
{
    public bool Same(AdapterConfig o) => o != null && Name == o.Name && Command == o.Command && SupportsImages == o.SupportsImages && Args.SequenceEqual(o.Args);
}

public static class Adapter
{
    public const int TimeoutMs = 120_000;
    public static string Dir => Path.Combine(Store.Shared.Dir, "adapter");
    public static string FilePath => Path.Combine(Dir, "adapter.json");

    public static string Hash(byte[] d) => Convert.ToHexString(SHA256.HashData(d)).ToLowerInvariant();

    /// Spec check. Returns the config, or a reason the user's AI can act on.
    public static (AdapterConfig, string) Parse(byte[] data)
    {
        JsonObject o;
        try { o = JsonNode.Parse(data) as JsonObject; } catch { o = null; }
        if (o == null) return (null, "adapter.json이 올바른 JSON 객체가 아니에요.");
        string Str(string k) { try { return o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null; } catch { return null; } }
        string name = Str("name"), command = Str("command");
        if (string.IsNullOrEmpty(name)) return (null, "\"name\"(문자열)이 필요해요.");
        if (string.IsNullOrEmpty(command)) return (null, "\"command\"(실행 파일 경로나 이름)가 필요해요.");
        var args = new List<string>();
        if (o["args"] != null)
        {
            if (o["args"] is not JsonArray arr) return (null, "\"args\"는 문자열 배열이어야 해요.");
            foreach (var a in arr)
            {
                if (a is JsonValue v && v.TryGetValue<string>(out var s)) args.Add(s);
                else return (null, "\"args\"는 문자열 배열이어야 해요.");
            }
        }
        bool images = false;
        if (o["supportsImages"] != null)
        {
            if (o["supportsImages"].GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return (null, "\"supportsImages\"는 true/false여야 해요.");
            images = (bool)o["supportsImages"];
        }
        string lowered = Encoding.UTF8.GetString(data).ToLowerInvariant();
        if (new[] { "api_key", "apikey", "\"sk-", "secret", "password", "token\"" }.Any(lowered.Contains))
            return (null, "adapter.json에 API 키나 비밀값을 넣으면 안 돼요. AI CLI가 이미 가진 로그인/설정을 써 주세요.");
        return (new AdapterConfig(name.Length > 40 ? name[..40] : name, command, args, images), null);
    }

    /// The file on disk right now (config or error, plus its hash). Null when there is no adapter.json.
    public static (AdapterConfig Config, string Error, string Hash)? Current()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var d = File.ReadAllBytes(FilePath);
            if (d.Length >= 64 * 1024) return null;
            var (c, e) = Parse(d);
            return (c, e, Hash(d));
        }
        catch { return null; }
    }

    /// The adapter in use: only when the user approved exactly this file content.
    public static AdapterConfig Active
    {
        get
        {
            byte[] d = null;
            try { if (File.Exists(FilePath)) d = File.ReadAllBytes(FilePath); } catch { }
            return ActiveConfig(d, Store.Shared.State.AdapterHash);
        }
    }

    /// Any change to the file (even one byte) means the user must approve it again.
    public static AdapterConfig ActiveConfig(byte[] data, string approved) =>
        data == null || approved == null || Hash(data) != approved ? null : Parse(data).Item1;

    /// stdout → reply. Either JSONL ({"type":"text"|"done"|"error"}) or plain text.
    public static (string Text, string Error) ParseOutput(string s)
    {
        var lines = (s ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        static JsonObject Obj(string l)
        {
            if (!l.StartsWith("{")) return null;
            try { return JsonNode.Parse(l) is JsonObject o && o["type"] is JsonValue ? o : null; } catch { return null; }
        }
        if (lines.Count > 0 && Obj(lines[0]) != null)
        {
            var text = new StringBuilder();
            foreach (var l in lines)
            {
                var o = Obj(l);
                if (o == null) { text.Append(l).Append('\n'); continue; }
                switch ((string)o["type"])
                {
                    case "text": text.Append((string)o["text"] ?? ""); break;
                    case "error":
                        string m = (string)o["message"];
                        return (null, m == null ? "어댑터가 오류를 알렸어요." : m.Length > 500 ? m[..500] : m);
                }
            }
            string t = text.ToString().Trim();
            return t.Length == 0 ? (null, "어댑터 응답에 글이 없었어요.") : (t, null);
        }
        string p = (s ?? "").Trim();
        return p.Length == 0 ? (null, "어댑터 응답이 비어 있었어요.") : (p, null);
    }

    public static JsonObject Request(string system, IEnumerable<(string role, string content)> messages, IList<string> images, bool wantJson)
    {
        var r = new JsonObject
        {
            ["v"] = 1, ["system"] = system,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.role, ["content"] = m.content }).ToArray()),
            ["wantJson"] = wantJson,
        };
        if (images != null && images.Count > 0) r["images"] = new JsonArray(images.Select(i => (JsonNode)i).ToArray());
        return r;
    }

    public static JsonObject PingRequest() =>
        Request("너는 데스크톱 펫 공룡 DinoPet의 대화 상대야.", new[] { ("user", "안녕! 한 문장으로 인사해 줘") }, null, false);

    /// Runs the adapter once (blocking; call off the UI thread). Hidden window, no shell.
    public static (string Reply, string Error, string Stderr) RunSync(AdapterConfig c, JsonObject request, int timeoutMs = TimeoutMs, Action<Process> started = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Environment.ExpandEnvironmentVariables(c.Command),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in c.Args) psi.ArgumentList.Add(a);
        try { Directory.CreateDirectory(Dir); psi.WorkingDirectory = Dir; } catch { }
        Process p;
        try { p = Process.Start(psi); }
        catch (Exception ex) { return (null, "어댑터를 실행하지 못했어요: " + ex.Message, ""); }
        if (p == null) return (null, "어댑터를 실행하지 못했어요.", "");
        using (p)
        {
            started?.Invoke(p);
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = ReadAllAsync(p.StandardError.BaseStream);
            try { p.StandardInput.Write(request.ToJsonString()); p.StandardInput.Close(); } catch { }
            bool exited = p.WaitForExit(timeoutMs);
            if (!exited) { try { p.Kill(true); } catch { } }
            string err = "";
            try { errTask.Wait(3000); err = errTask.IsCompletedSuccessfully ? DecodeStderr(errTask.Result) : ""; } catch { }
            if (err.Length > 1500) err = err[^1500..];
            if (!exited) return (null, $"어댑터가 {timeoutMs / 1000}초 안에 대답하지 않았어요.", err);
            string output = "";
            try { outTask.Wait(3000); output = outTask.IsCompletedSuccessfully ? outTask.Result : ""; } catch { }
            var (text, perr) = ParseOutput(output);
            if (perr != null) return (null, p.ExitCode == -1 ? "멈췄어요." : perr, err);
            if (p.ExitCode != 0) return (null, $"어댑터가 오류로 끝났어요 (종료 코드 {p.ExitCode}).", err);
            return (text, null, err);
        }
    }

    static async Task<byte[]> ReadAllAsync(Stream s)
    {
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// stderr is usually UTF-8, but Windows tools (and .NET crash messages) often write the system code page (e.g. CP949).
    public static string DecodeStderr(byte[] d)
    {
        string utf8 = new UTF8Encoding(false).GetString(d);
        if (!utf8.Contains('\uFFFD')) return utf8;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var ti = System.Globalization.CultureInfo.CurrentCulture.TextInfo;
            foreach (int cp in new[] { ti.OEMCodePage, ti.ANSICodePage })
            {
                string s = Encoding.GetEncoding(cp).GetString(d);
                if (!s.Contains('\uFFFD')) return s;
            }
        }
        catch { }
        return utf8;
    }

    /// Async wrapper; `done` runs on the UI thread.
    public static void Run(AdapterConfig c, JsonObject request, SynchronizationContext ui, Action<string, string, string> done,
                           int timeoutMs = TimeoutMs, Action<Process> started = null) =>
        new Thread(() =>
        {
            var r = RunSync(c, request, timeoutMs, started);
            ui.Post(_ => done(r.Reply, r.Error, r.Stderr), null);
        }) { IsBackground = true }.Start();

    /// Claude-style content blocks → (text, base64 images).
    public static (string, List<string>) Split(JsonArray content)
    {
        var text = new List<string>(); var images = new List<string>();
        foreach (var b in content.OfType<JsonObject>())
        {
            if ((string)b["type"] == "text" && (string)b["text"] is string t) text.Add(t);
            if ((string)b["type"] == "image" && (string)b["source"]?["data"] is string d) images.Add(d);
        }
        return (string.Join("\n", text), images);
    }

    // The prompt the user pastes into their other AI (same text as the macOS app)

    /// `customState`: DinoPet runs on a non-default state folder (tests, portable copies) → the check command names it.
    public static string Prompt(string exe, string stateDir, string adapterDir, bool windows = true, bool customState = false)
    {
        string check = windows ? $"\"{exe}\" --check-adapter" + (customState ? $" \"{stateDir}\"" : "")
                               : $"'{exe}' --check-adapter" + (customState ? $" '{stateDir}'" : "");
        string scriptExt = windows ? ", adapter.ps1" : ", adapter.sh";
        string windowsNote = windows ? "\n   - Windows에서 .ps1/.cmd는 command를 \"powershell.exe\"(args: [\"-NoProfile\",\"-ExecutionPolicy\",\"Bypass\",\"-File\",\"스크립트 경로\"])나 \"cmd.exe\"(args: [\"/c\",\"스크립트 경로\"])로 지정해." : "\n   - 스크립트는 실행 권한(chmod +x)을 주거나 command를 /usr/bin/python3 같은 인터프리터로 지정해.";
        return $$"""
        너는 이 컴퓨터에서 쓰이는 AI야. 데스크톱 펫 앱 DinoPet이 너를 대화 상대로 쓰려고 해.
        아래 규격에 맞춰 너 자신의 CLI(비대화형 모드)를 감싸는 어댑터를 만들고, 확인 명령을 실행해서 결과(OK/오류)를 사용자에게 알려 줘.

        - DinoPet 실행 파일: {{exe}}
        - DinoPet 상태 폴더: {{stateDir}}
        - 어댑터 폴더(여기에 만들어 줘): {{adapterDir}}

        [DinoPet 외부 AI 어댑터 규격 v1]
        1. 어댑터 폴더에 adapter.json을 만들어:
           {"name": "표시 이름(예: Gemini CLI)", "command": "실행 파일(절대 경로 권장)", "args": ["인자", "..."], "supportsImages": false}
           - 필요하면 같은 폴더에 변환 스크립트(예: adapter.py{{scriptExt}})를 두고 command/args로 그걸 실행해도 돼.{{windowsNote}}
           - 작업 폴더는 어댑터 폴더야. 창 없이 실행되고, 키보드 입력은 받을 수 없어.
        2. DinoPet은 대화 한 턴마다 command를 새로 실행하고, stdin으로 JSON 하나를 보낸 뒤 stdin을 닫아:
           {"v":1, "system":"시스템 지시", "messages":[{"role":"user"|"assistant", "content":"..."}], "images":["base64 PNG", ...](supportsImages일 때만, 없을 수 있음), "wantJson": true|false}
           - messages는 지금까지의 대화(마지막이 이번 사용자 말)야. system은 시스템 프롬프트로 써 줘.
           - wantJson이 true면 대답을 JSON 객체 하나로만 해야 해(설명·코드 블록 없이).
        3. 대답은 stdout으로 둘 중 하나의 형식으로 해:
           (a) 평문: 대답 글 그대로
           (b) JSONL: 한 줄에 하나씩 {"type":"text","text":"..."} … 마지막에 {"type":"done"}
               실패하면 {"type":"error","message":"사용자에게 보일 이유"}
        4. 정상이면 종료 코드 0, 120초 안에 끝나야 해. stderr는 로그로만 쓰여.
        5. API 키 같은 비밀값은 adapter.json이나 스크립트에 절대 쓰지 마. 네 CLI가 이미 가진 로그인/설정을 써.
        6. 도구 실행·파일 수정·명령 실행은 하지 말고 글로만 대답하게 설정해(가능하면 CLI의 도구를 끄는 옵션을 써).

        예시 입력(stdin): {"v":1,"system":"너는 다정한 공룡 친구야.","messages":[{"role":"user","content":"안녕!"}],"wantJson":false}
        예시 출력(stdout, JSONL): {"type":"text","text":"안녕! 반가워 🦖"}
                                  {"type":"done"}

        다 만들었으면 이 명령으로 확인해: {{check}}
        - "OK"가 나오면 사용자에게 "DinoPet 화면에서 [연결]을 눌러 주세요"라고 알려 줘.
        - 오류가 나오면 이유를 보고 어댑터를 고친 뒤 다시 확인해.
        """;
    }

    // CLI helpers

    /// `--mock-adapter [jsonl|plain|error|sleep]`: a fake external AI for tests. Echoes the last user message.
    public static int MockMain(string mode)
    {
        // WinExe with redirected pipes has no console: never touch Console.*Encoding, wrap the raw streams instead
        using var rd = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        string input = rd.ReadToEnd();
        JsonObject o = null;
        try { o = JsonNode.Parse(input) as JsonObject; } catch { }
        string last = "";
        try { last = (string)(o?["messages"] as JsonArray)?.LastOrDefault()?["content"] ?? ""; } catch { }
        string reply = (bool?)o?["wantJson"] == true ? "{\"note\":\"mock\"}" : "(가짜 AI) " + (last.Length > 200 ? last[..200] : last);
        switch (mode)
        {
            case "plain": w.WriteLine(reply); break;
            case "error": w.WriteLine("{\"type\":\"error\",\"message\":\"가짜 AI 오류\"}"); break;
            case "sleep": Thread.Sleep(30_000); w.WriteLine(reply); break;
            default:
                w.WriteLine(new JsonObject { ["type"] = "text", ["text"] = reply }.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                w.WriteLine("{\"type\":\"done\"}");
                break;
        }
        w.Flush();
        return 0;
    }

    /// `--check-adapter`: spec check + ping, printed (and saved to adapter\check.txt) so the user's AI can fix things itself.
    public static int CheckMain()
    {
        try { return CheckCore(); }
        catch (Exception ex)
        {
            // e.g. DINOPET_STATE_DIR points somewhere that can't be created or read
            string dir = Environment.GetEnvironmentVariable("DINOPET_STATE_DIR");
            Print(new List<string> { "오류: DinoPet 상태 폴더를 열 수 없어요" + (string.IsNullOrEmpty(dir) ? "." : $" (DINOPET_STATE_DIR={dir}).") + " 경로를 확인해 주세요.", "자세히: " + ex.Message });
            return 1;
        }
    }

    static void Print(List<string> lines)
    {
        try
        {
            using var w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            foreach (var l in lines) w.WriteLine(l);
        }
        catch { }
    }

    static int CheckCore()
    {
        var lines = new List<string> { "어댑터 파일: " + FilePath };
        int code = 1;
        var cur = Current();
        if (cur == null) lines.Add("오류: adapter.json이 없어요.");
        else if (cur.Value.Config == null) lines.Add("오류: " + (cur.Value.Error ?? "규격에 맞지 않아요."));
        else
        {
            var c = cur.Value.Config;
            lines.Add($"이름: {c.Name} · 명령: {string.Join(" ", new[] { c.Command }.Concat(c.Args))} · 그림 입력: {(c.SupportsImages ? "예" : "아니요")}");
            var r = RunSync(c, PingRequest());
            if (r.Reply != null)
            {
                lines.Add("응답: " + (r.Reply.Length > 200 ? r.Reply[..200] : r.Reply));
                lines.Add(Store.Shared.State.AdapterHash == cur.Value.Hash ? "OK (이미 연결돼 있어요)" : "OK — DinoPet 화면에서 [연결]을 눌러 주세요.");
                code = 0;
            }
            else
            {
                lines.Add("오류: " + (r.Error ?? "알 수 없는 오류"));
                if (!string.IsNullOrEmpty(r.Stderr)) lines.Add("stderr:\n" + r.Stderr);
            }
        }
        Print(lines);
        try { Directory.CreateDirectory(Dir); File.WriteAllLines(Path.Combine(Dir, "check.txt"), lines); } catch { }
        return code;
    }
}
