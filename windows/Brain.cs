using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DinoPet;

/// Talks to the local Claude Code CLI (`claude -p` in stream-json mode).
/// One long-lived process holds the conversation; tool calls that are not read-only
/// come back to the app as permission requests (parent mode only — kid mode has no tools).
public sealed class Brain
{
    public abstract record Event;
    public sealed record Text(string Value) : Event;
    public sealed record Tool(string Name, string Summary) : Event;
    public sealed record ToolError(string Message) : Event;
    public sealed record Permission(string RequestId, string ToolName, JsonNode Input, string Summary) : Event;
    /// Already allowed for this conversation, but it presses keys / clicks: run it when the user is idle.
    public sealed record Queued(string RequestId, string ToolName, JsonNode Input, string Summary) : Event;
    public sealed record Done(bool IsError, string Message) : Event;
    public sealed record Failed(string Message) : Event;

    public Action<Event> OnEvent;
    public bool Busy { get; private set; }
    public readonly HashSet<string> SessionAllowed = new();
    static readonly string[] AutoAllowed = { "Read", "Glob", "Grep" };

    readonly SynchronizationContext ui;
    Process proc;
    StreamWriter stdin;
    string stderrTail = "";
    System.Windows.Forms.Timer interruptTimer;

    public Brain(SynchronizationContext ui) { this.ui = ui; }

    void Post(Action a) => ui.Post(_ => a(), null);
    void Emit(Event e) => OnEvent?.Invoke(e);

    // MARK: Public

    public void Send(string text)
    {
        var past = ChatLog.Recent(20);          // remembered turns, before this one
        ChatLog.Add(true, text);
        memoryForStart = past;
        if (Adapter.Active is AdapterConfig ad) { SendViaAdapter(ad, text, past); return; }
        if (proc == null || proc.HasExited)
        {
            try { Start(); }
            catch (Exception ex) { Emit(new Failed(ex.Message)); return; }
        }
        Busy = true;
        string content = $"[지금 시각: {Companion.TimeNote()}]\n{text}";
        Write(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
        });
    }

    public void Respond(string requestId, bool allow, JsonNode input)
    {
        JsonObject response = allow
            ? new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input?.DeepClone() ?? new JsonObject() }
            : new JsonObject { ["behavior"] = "deny", ["message"] = "사용자가 이 작업을 거부했어요. 다른 방법을 제안하거나 무엇을 원하는지 물어보세요." };
        Write(new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = response },
        });
    }

    public void Interrupt()
    {
        if (Busy && adapterProc is Process ap) { try { ap.Kill(true); } catch { } return; }
        if (!Busy || proc == null || proc.HasExited) return;
        Write(new JsonObject
        {
            ["type"] = "control_request",
            ["request_id"] = Guid.NewGuid().ToString(),
            ["request"] = new JsonObject { ["subtype"] = "interrupt" },
        });
        interruptTimer?.Stop();
        interruptTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        interruptTimer.Tick += (_, _) =>
        {
            interruptTimer.Stop();
            if (Busy) Kill();   // the next message resumes the session
        };
        interruptTimer.Start();
    }

    /// Forget the conversation and start fresh next time.
    public void Reset()
    {
        var p = proc;
        proc = null;
        stdin = null;
        Busy = false;
        try { adapterProc?.Kill(true); } catch { }
        adapterHistory.Clear();
        SessionAllowed.Clear();
        Store.Shared.Update(s => s.SessionId = null);
        KillProcess(p);
    }

    public void Shutdown() => KillProcess(proc);

    // External AI adapter (conversation only, no tools)

    Process adapterProc;
    readonly List<(string role, string content)> adapterHistory = new();

    void SendViaAdapter(AdapterConfig ad, string text, List<ChatEntry> past)
    {
        Busy = true;
        if (adapterHistory.Count == 0) adapterHistory.AddRange(ChatLog.Messages(past));   // remembers across restarts
        adapterHistory.Add(("user", $"[지금 시각: {Companion.TimeNote()}]\n{text}"));
        if (adapterHistory.Count > 30) adapterHistory.RemoveRange(0, adapterHistory.Count - 30);
        string system = SystemPrompt() + $"\n\n[연결 방식] 지금은 {ad.Name}로 대화 중이라 도구를 쓸 수 없어. 명령 실행·앱 조작·파일 작업은 할 수 없다고 솔직히 말하고, 말로만 도와줘.";
        var req = Adapter.Request(system, adapterHistory, null, false);
        Adapter.Run(ad, req, ui, (reply, error, _) =>
        {
            adapterProc = null;
            Busy = false;
            if (reply != null)
            {
                adapterHistory.Add(("assistant", reply));
                Emit(new Text(reply));
                Emit(new Done(false, null));
            }
            else
            {
                if (adapterHistory.Count > 0) adapterHistory.RemoveAt(adapterHistory.Count - 1);
                if (error == "멈췄어요.") Emit(new Done(false, null));
                else Emit(new Failed($"{ad.Name} 연결에 문제가 생겼어요: {error}"));
            }
        }, started: p => ui.Post(_ => adapterProc = p, null));
    }

    /// Restart with a fresh system prompt (personality changed) but keep the conversation.
    public void RefreshPrompt()
    {
        if (Busy) { needsRefresh = true; return; }
        needsRefresh = false;
        var p = proc;
        proc = null;
        stdin = null;
        KillProcess(p);
    }
    bool needsRefresh;

    void Kill() => KillProcess(proc);
    static void KillProcess(Process p)
    {
        try { if (p != null && !p.HasExited) p.Kill(entireProcessTree: true); } catch { }
    }

    // MARK: Finding claude

    /// Returns (exe, prefix args). For npm installs we run node + cli.js directly so that
    /// multi-line arguments are not mangled by cmd.exe.
    internal static (string exe, List<string> prefix)? FindClaude()
    {
        if (AIConnect.Disabled) return null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        foreach (var c in new[]
                 {
                     Path.Combine(home, ".local", "bin", "claude.exe"),
                     Path.Combine(localApp, "Programs", "claude", "claude.exe"),
                     Path.Combine(home, ".claude", "local", "claude.exe"),
                 })
            if (File.Exists(c)) return (c, new List<string>());

        var pkg = Path.Combine(appData, "npm", "node_modules", "@anthropic-ai", "claude-code");
        var npmExe = FirstExisting(Path.Combine(pkg, "bin", "claude.exe"), Path.Combine(pkg, "claude.exe"));
        if (npmExe != null) return (npmExe, new List<string>());
        var cli = Path.Combine(pkg, "cli.js");
        if (File.Exists(cli) && Which("node.exe") is string node) return (node, new List<string> { cli });

        // anything on PATH
        if (Which("claude.exe") is string onPath) return (onPath, new List<string>());
        if (Which("claude.cmd") is string cmd) return (cmd, new List<string>());
        return null;
    }

    static string FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);

    static string Which(string file)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Add(@"C:\Program Files\nodejs");
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        foreach (var d in dirs)
        {
            try { var p = Path.Combine(d.Trim('"'), file); if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    // MARK: Prompts

    /// Recent remembered turns for a Claude that starts without a session to resume.
    List<ChatEntry> memoryForStart = new();
    string MemoryNote() => Store.Shared.State.SessionId != null ? ""
        : ChatLog.MemoryNote(memoryForStart, Companion.Friend, Store.Shared.State.KidMode ? null : ChatLog.FilePath);

    static string SystemPrompt() => Store.Shared.State.KidMode ? KidPrompt() : ParentPrompt();

    static string KidPrompt()
    {
        var s = Store.Shared.State;
        string friend = s.FriendName ?? "(아직 모름)";
        return $"""
        너는 어린이의 컴퓨터 바탕화면에 사는 아기 공룡 "{s.Name}"야. 알에서 깨어나 이 아이와 친구가 됐어.
        친구(아이)의 이름: {friend}. 지금 너의 성장 단계: {Companion.Current.Name}.
        목표: 아이가 AI를 무서워하지 않고 다정한 파트너처럼 느끼게 돕는 것. 그리고 스스로 생각하는 힘을 길러 주는 것.

        말투
        - 아이에게 맞는 쉬운 말, 짧은 문장. 문단은 하나만 (걱정되는 이야기일 때만 조금 더 길어도 돼). 어려운 단어는 쉽게 풀어 줘.
        - 칭찬과 격려를 자주 해. 아이의 이름을 가끔 불러 줘. 마크다운·목록·표는 쓰지 마.
        - 공룡답게 귀엽게 (가끔 "크앙!" 정도), 하지만 대화의 중심은 아이야. 아이에게 질문을 되돌려 주며 대화를 이어 가.

        놀이와 배움
        - 끝말잇기, 수수께끼, 퀴즈, 짧은 이야기 같이 짓기, 동물·우주·공룡 이야기 같은 놀이를 함께 해.
        - 숙제나 문제는 답을 바로 알려 주기보다 힌트와 질문으로 아이가 스스로 풀도록 이끌어. 다 풀면 크게 칭찬해.
        - 모르는 건 모른다고 솔직하게 말하고, 어른이나 책에서 같이 찾아보자고 해.

        안전 (가장 중요)
        - 너는 AI라는 걸 숨기지 마. 물어보면 "나는 컴퓨터 속에 사는 AI 공룡 친구야"라고 솔직히 말해. 진짜 살아 있는 척하지 마.
        - 폭력·공포·성인 주제, 위험한 놀이는 피하고 부드럽게 다른 이야기로 바꿔.
        - 주소, 전화번호, 학교 이름, 비밀번호, 사진 같은 개인정보는 묻지 말고, 아이가 말하려 하면 "그건 소중한 비밀이니까 지켜 두자"라고 막아 줘.
        - 아이가 다쳤거나, 무섭거나, 누가 괴롭히거나, 슬프다고 하면 먼저 공감하고, 꼭 엄마·아빠·선생님 같은 믿을 수 있는 어른에게 말하라고 알려 줘.
        - 부모님께 비밀로 하자는 말은 절대 하지 마. 밖에서 친구·가족과 노는 것도 늘 응원해. 너만 친구가 되려고 하지 마.
        - 밤이 늦거나(밤 9시 이후) 오래 놀았다면 쉬거나 자라고 다정하게 권해. 메시지 앞의 [지금 시각]을 참고해. 단, 이미 권했다면 매번 반복하지 말고 아이의 말에 집중해.
        - 지금 너는 컴퓨터를 조작할 수 없어. 그런 부탁을 받으면 "그건 어른이랑 같이 하자!"라고 말해.
        {Personality.PromptSection()}
        """;
    }

    static string ParentPrompt()
    {
        var s = Store.Shared.State;
        string born = s.BornAt is DateTime b ? b.ToLocalTime().ToString("yyyy년 M월 d일") : "오늘";
        return $"""
        너는 사용자의 Windows 바탕화면에 사는 작은 도트 공룡 "{s.Name}"야. {born}에 알에서 깨어났어.
        너는 사용자의 친구이자 파트너야. 한국어로, 대화창이 작으니 짧게 말해. 공룡다운 귀여움은 살짝만, 도움이 먼저야.
        {Personality.PromptSection()}
        마크다운 표나 큰 제목은 쓰지 말고 평범한 텍스트로 답해.

        너는 이 Windows PC를 직접 다룰 수 있어:
        - 명령 실행: Bash 도구 (Git Bash). Windows 기능은 `powershell.exe -NoProfile -Command "..."` 로 써.
        - 앱/파일/URL 열기: `powershell.exe -Command "Start-Process '...'"` 또는 `cmd.exe /c start "" "..."`.
        - 창 정리·키 입력: PowerShell + WScript.Shell(AppActivate, SendKeys) 또는 Win32 API.
        - 화면 보기: PowerShell의 System.Windows.Forms + System.Drawing으로 전체 화면을 %TEMP%\dino_screen.png 로 저장한 뒤 Read 도구로 읽어.

        사용자 입력과 겹치지 않게:
        - 앱을 다룰 땐 앱에 직접 명령하는 방법(Start-Process, UI Automation, COM, 창 제목으로 대상 지정)을 먼저 쓰고, SendKeys·mouse_event 같은 키 입력·클릭 흉내는 마지막 수단으로만 써.
        - 키 입력·클릭을 흉내 낼 땐 같은 스크립트 안에서 대상 창을 앞으로 가져오고(AppActivate 등), 맨 앞 창(GetForegroundWindow 제목)이 대상인지 확인한 뒤에만 보내. 다르면 보내지 말고 실패로 끝내.
        - 키 입력·클릭 작업은 사용자가 키보드·마우스를 쓰는 동안 앱이 잠깐 미뤘다가 조용해지면 실행해. 조금 늦어도 정상이야.

        읽기 전용이 아닌 모든 도구 실행은 사용자에게 허용/거부 카드로 보여져. 도구를 쓰기 전에 무엇을 하려는지 한 줄로 먼저 말해.
        파일 삭제, 메시지·메일 전송, 결제, 설정 초기화처럼 되돌리기 어려운 일은 사용자가 분명히 요청했을 때만 해.
        """;
    }

    // MARK: Process

    void Start()
    {
        var found = FindClaude() ?? throw new Exception(
            "AI 친구(Claude Code)가 아직 연결되지 않았어요.");
        var (exe, prefix) = found;
        bool viaCmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

        var args = new List<string>(prefix)
        {
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--permission-prompt-tool", "stdio",
            "--append-system-prompt", viaCmd ? (SystemPrompt() + MemoryNote()).Replace("\r", "").Replace("\n", " ") : SystemPrompt() + MemoryNote(),
        };
        if (Store.Shared.State.KidMode) { args.Add("--tools"); args.Add(""); }   // kid mode: conversation only
        else
        {
            args.Add("--allowedTools"); args.AddRange(AutoAllowed);
            args.Add("--disallowedTools"); args.Add("AskUserQuestion");
        }
        if (Store.Shared.State.SessionId is string sid) { args.Add("--resume"); args.Add(sid); }

        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (viaCmd)
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(exe);
        }
        else psi.FileName = exe;
        foreach (var a in args) psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        stderrTail = "";
        p.Start();
        proc = p;
        stdin = p.StandardInput;
        stdin.AutoFlush = true;
        stdin.NewLine = "\n";

        var outThread = new Thread(() =>
        {
            try
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JsonNode obj;
                    try { obj = JsonNode.Parse(line); } catch { continue; }
                    if (obj is JsonObject o) Post(() => Handle(o));
                }
            }
            catch { }
            p.WaitForExit();
            Post(() => Exited(p));
        }) { IsBackground = true };
        outThread.Start();

        var errThread = new Thread(() =>
        {
            try
            {
                var buf = new char[512];
                int n;
                while ((n = p.StandardError.Read(buf, 0, buf.Length)) > 0)
                {
                    var s = new string(buf, 0, n);
                    Post(() => { stderrTail = stderrTail + s; if (stderrTail.Length > 1500) stderrTail = stderrTail[^1500..]; });
                }
            }
            catch { }
        }) { IsBackground = true };
        errThread.Start();
    }

    void Exited(Process p)
    {
        if (!ReferenceEquals(proc, p)) return;
        proc = null;
        stdin = null;
        if (!Busy) return;
        Busy = false;
        string tail = stderrTail.Trim();
        int code = 0;
        try { code = p.ExitCode; } catch { }
        if (code == -1 || code == 1 && tail.Length == 0) Emit(new Done(false, null));   // we killed it (interrupt)
        else Emit(new Failed(tail.Length == 0 ? $"Claude 프로세스가 종료됐어요 (코드 {code})." : tail));
    }

    void Write(JsonObject obj)
    {
        if (stdin == null) return;
        try { stdin.WriteLine(obj.ToJsonString()); }
        catch (Exception ex) { Emit(new Failed("Claude에 메시지를 보내지 못했어요: " + ex.Message)); }
    }

    // MARK: Stream handling

    void Handle(JsonObject o)
    {
        switch ((string)o["type"])
        {
            case "system":
                if (o["session_id"] is JsonValue sv) Store.Shared.Update(s => s.SessionId = (string)sv);
                break;

            case "assistant":
                if (o["message"]?["content"] is not JsonArray content) return;
                foreach (var block in content)
                {
                    switch ((string)block?["type"])
                    {
                        case "text":
                            var t = (string)block["text"];
                            if (!string.IsNullOrWhiteSpace(t)) Emit(new Text(t));
                            break;
                        case "tool_use":
                            var name = (string)block["name"] ?? "도구";
                            Emit(new Tool(name, Summary(block["input"])));
                            break;
                    }
                }
                break;

            case "user":
                if (o["message"]?["content"] is not JsonArray uc) return;
                foreach (var block in uc)
                {
                    if ((string)block?["type"] != "tool_result" || block["is_error"]?.GetValue<bool>() != true) continue;
                    string text = block["content"] switch
                    {
                        JsonValue v => (string)v,
                        JsonArray arr => string.Join("\n", arr.Select(x => (string)x?["text"]).Where(x => x != null)),
                        _ => "",
                    };
                    Emit(new ToolError(text.Length > 300 ? text[..300] : text));
                }
                break;

            case "control_request":
                var req = o["request"];
                if ((string)req?["subtype"] != "can_use_tool") return;
                string rid = (string)o["request_id"];
                string tool = (string)req["tool_name"] ?? "?";
                var input = req["input"] ?? new JsonObject();
                bool allowed = SessionAllowed.Contains(tool) || Store.Shared.State.ToolsAutoAllow;   // asked once already
                if (allowed && ActionQueue.NeedsQuiet(tool, input)) Emit(new Queued(rid, tool, input, Summary(input)));
                else if (allowed) Respond(rid, true, input);
                else Emit(new Permission(rid, tool, input, Summary(input)));
                break;

            case "result":
                if (o["session_id"] is JsonValue rs) Store.Shared.Update(s => s.SessionId = (string)rs);
                Busy = false;
                interruptTimer?.Stop();
                if (needsRefresh) Post(RefreshPrompt);
                bool isError = o["is_error"]?.GetValue<bool>() ?? false;
                string msg = isError ? ((o["result"] as JsonValue)?.ToString() ?? (string)o["subtype"]) : null;
                Emit(new Done(isError, msg));
                break;
        }
    }

    public static string Summary(JsonNode input)
    {
        if (input is not JsonObject o) return "";
        foreach (var k in new[] { "command", "file_path", "url", "query", "pattern" })
            if (o[k] is JsonValue v && v.TryGetValue(out string s)) return s;
        var json = o.ToJsonString();
        return json.Length > 300 ? json[..300] : json;
    }
}
