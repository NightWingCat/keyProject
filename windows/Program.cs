namespace DinoPet;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();

        using var mutex = new Mutex(true, "DinoPet.SingleInstance", out bool first);
        if (!first) return 0;   // already running

        ApplicationConfiguration.Initialize();
        Application.Run(new App());
        return 0;
    }
}

static class SelfTest
{
    public static int Run()
    {
        int fails = 0;
        var lines = new List<string>();
        void Check(string name, bool ok) { lines.Add((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
        foreach (var (input, want) in new[] { ("나는 민수야", "민수"), ("내 이름은 서연이에요", "서연"), ("지우", "지우"),
                                              ("저는 하준입니다", "하준"), ("  다은!! ", "다은"), ("난 유나야", "유나") })
        {
            var got = Companion.ExtractName(input);
            Check($"ExtractName({input}) = {got}", got == want);
        }
        Check("sanitize strips emoji", Speaker.Sanitize("안녕 🦖 크앙! ♥") == "안녕  크앙!");
        Check("stage 0", Companion.StageFor(0).Level == 0);
        Check("stage 1", Companion.StageFor(30).Level == 1);
        Check("stage 3", Companion.StageFor(999).Level == 3);
        Check("dino sprite 24x24", Sprites.Dino.W == 24 && Sprites.Dino.H == 24);
        Check("dressed stage 3 has crown", Sprites.Dressed(Sprites.Dino, 3)[13, 0] == 'y');
        // action queue: waits while the user types, runs when quiet, cancels
        double idle = 0.2;
        var q = new ActionQueue { IdleSeconds = () => idle };
        q.Add(new ActionQueue.Item("1", "Bash", null, "")); q.Add(new ActionQueue.Item("2", "Bash", null, ""));
        Check("queue waits while user is typing", q.Next() == null && q.Waiting);
        idle = 2;
        Check("queue runs in order when quiet", q.Next()?.Id == "1" && q.Count == 1);
        idle = 0.1;
        Check("queue pauses again on new input", q.Next() == null);
        Check("queue cancel drops all", q.CancelAll().Count == 1 && q.Count == 0);
        System.Text.Json.Nodes.JsonObject Cmd(string c) => new() { ["command"] = c };
        Check("keystroke needs quiet", ActionQueue.NeedsQuiet("Bash", Cmd("osascript -e 'tell application \"System Events\" to keystroke \"a\"'")));
        Check("plain command runs right away", !ActionQueue.NeedsQuiet("Bash", Cmd("ls ~/Desktop")));
        Check("windows sendkeys needs quiet", ActionQueue.NeedsQuiet("Bash", Cmd("powershell -c \"$w.SendKeys('a')\"")));

        // custom look: grid validation and save/load
        var good = Enumerable.Repeat(new string('.', 24), 10).Concat(Enumerable.Repeat("...oooooooooooooooooo...", 14)).ToList();
        System.Text.Json.Nodes.JsonObject Obj(IEnumerable<string> rows) => new()
        {
            ["name"] = "네모", ["base"] = new System.Text.Json.Nodes.JsonArray(rows.Select(r => (System.Text.Json.Nodes.JsonNode)r).ToArray()),
        };
        Check("grid ok", Designer.Validate(Obj(good)) != null);
        Check("grid wrong size rejected", Designer.Validate(Obj(good.Take(20))) == null);
        Check("grid off by one padded", Designer.Validate(Obj(good.Take(23)))?.Base.Count == 24);
        Check("grid bad char rejected", Designer.Validate(Obj(good.Select(r => r.Replace('o', '@')))) == null);
        Check("grid empty rejected", Designer.Validate(Obj(Enumerable.Repeat(new string('.', 24), 24))) == null);
        Check("reply with text around JSON parses", Designer.Parse("여기 있어!\n" + Obj(good).ToJsonString() + "\n끝") != null);
        var look = Designer.Validate(Obj(good));
        var json = System.Text.Json.JsonSerializer.Serialize(new PetState { CustomLook = look },
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        var back = System.Text.Json.JsonSerializer.Deserialize<PetState>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        Check("custom look save/load", back.CustomLook?.Name == "네모" && back.CustomLook.Base.SequenceEqual(look.Base) && json.Contains("\"customLook\""));
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), lines);
        Console.WriteLine(string.Join(Environment.NewLine, lines));
        return fails == 0 ? 0 : 1;
    }
}
