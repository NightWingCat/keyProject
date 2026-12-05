namespace DinoPet;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();

        // After a self-update the old exe may still be closing: wait for it instead of quitting.
        bool afterUpdate = args.Contains("--after-update");
        using var mutex = new Mutex(false, "DinoPet.SingleInstance");
        bool first;
        try { first = mutex.WaitOne(afterUpdate ? 20_000 : 0); } catch (AbandonedMutexException) { first = true; }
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

        // look requests: notes, references, friendly failures
        var body = new System.Text.Json.Nodes.JsonArray();
        for (int r = 0; r < 24; r++) body.Add(r >= 6 && r <= 21 ? "...." + new string('g', 16) + "...." : new string('.', 24));
        var lookJson = new System.Text.Json.Nodes.JsonObject { ["name"] = "주황용", ["note"] = "비슷한 느낌의 새 친구로 그려 봤어!", ["base"] = body }.ToJsonString();
        var o1 = Designer.Read(lookJson, null, false);
        Check("design: note kept with look", o1.Kind == Designer.Kind.Look && o1.Note.Contains("새 친구") && o1.Look.Name == "주황용");
        var o2 = Designer.Read("{\"needReference\":\"치즈 고양이\"}", null, true);
        Check("design: reference request", o2.Kind == Designer.Kind.NeedReference && o2.Query == "치즈 고양이");
        Check("design: no reference when not allowed (kid mode)", Designer.Read("{\"needReference\":\"펭귄\"}", null, false).Kind == Designer.Kind.Failed);
        var o4 = Designer.Read(null, "Invalid API key · Please run /login", false);
        Check("design: auth failure → connect", o4.Auth && !o4.Friendly.Contains("API") && o4.Detail.Contains("login"));
        Check("design: bad reply → friendly retry", Designer.Read("음… 못 그리겠어", null, false).Friendly.Contains("다시"));
        Check("design: prompt has original-character rule", Designer.Prompt.Contains("복제본") && Designer.Prompt.Contains("needReference"));

        // updates
        Check("update: version compare", Updater.Compare("v1.2.10", "1.2.9") > 0 && Updater.Compare("1.1", "1.1.0") == 0 && Updater.Compare("v1.0.0", "1.1.0") < 0 && Updater.Compare("2.0.0-beta", "1.9.9") > 0);
        var rel = Updater.ParseRelease("{\"tag_name\":\"v1.2.0\",\"draft\":false,\"prerelease\":false,\"body\":\"새 기능\",\"assets\":[{\"name\":\"DinoPet-win-x64.exe\",\"browser_download_url\":\"https://example.com/a.exe\"},{\"name\":\"SHA256SUMS\",\"browser_download_url\":\"https://example.com/s\"}]}");
        Check("update: release JSON parse", rel?.Version == "v1.2.0" && rel.Assets.Count == 2 && rel.Notes == "새 기능");
        Check("update: drafts and junk ignored", Updater.ParseRelease("{\"tag_name\":\"v9\",\"draft\":true}") == null && Updater.ParseRelease("<html>") == null);
        var blob = System.Text.Encoding.UTF8.GetBytes("dino");
        var sums = Updater.ParseSums($"{new string('0', 64)}  DinoPet-mac.zip\n{Updater.Sha256(blob)} *DinoPet-win-x64.exe\n");
        Check("update: SHA256SUMS parse", sums.Count == 2 && sums.ContainsKey("DinoPet-mac.zip"));
        Check("update: SHA256 match accepted", Updater.Verify(blob, "DinoPet-win-x64.exe", sums));
        Check("update: SHA256 mismatch rejected", !Updater.Verify(System.Text.Encoding.UTF8.GetBytes("evil"), "DinoPet-win-x64.exe", sums) && !Updater.Verify(blob, "missing.exe", sums));
        Check("update: version from VERSION file", Updater.Current != "0.0.0" && Updater.Current.Split('.').Length == 3);
        // in-place swap on a copy (no start): old file kept as *.old.exe, new bytes in place
        string tdir = Path.Combine(Path.GetTempPath(), "dinopet-swap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tdir);
        string fake = Path.Combine(tdir, "MyDino.exe");
        File.WriteAllText(fake, "old");
        var (sf, _) = Updater.Swap(System.Text.Encoding.UTF8.GetBytes("new"), fake, start: false);
        Check("update: swap renames old and writes new", sf == Updater.Failure.None && File.ReadAllText(fake) == "new" && File.ReadAllText(Path.Combine(tdir, "MyDino.old.exe")) == "old");
        try { Directory.Delete(tdir, true); } catch { }

        // AI connection status
        Check("ai: not found → missing", AIConnect.Classify(false, "", 0) == AIStatus.Missing);
        Check("ai: loggedIn false → loggedOut", AIConnect.Classify(true, "{\"loggedIn\": false}", 1) == AIStatus.LoggedOut);
        Check("ai: loggedIn true → ok", AIConnect.Classify(true, "noise\n{\"loggedIn\": true, \"authMethod\": \"x\"}", 0) == AIStatus.Ok);
        Check("ai: old CLI without auth status → ok", AIConnect.Classify(true, "error: unknown command 'auth'", 1) == AIStatus.Ok);
        Check("ai: API key counts as connected", AIConnect.Classify(true, "{\"loggedIn\": false}", 1, true) == AIStatus.Ok);
        Check("ai: auth errors detected", AIConnect.IsAuthError("Invalid API key · Please run /login") && !AIConnect.IsAuthError("파일을 찾을 수 없어요"));
        string prevNoAi = Environment.GetEnvironmentVariable("DINOPET_NO_AI");
        Environment.SetEnvironmentVariable("DINOPET_NO_AI", "1");
        Check("ai: DINOPET_NO_AI hides claude", Brain.FindClaude() == null && AIConnect.Disabled);
        Environment.SetEnvironmentVariable("DINOPET_NO_AI", prevNoAi);

        // personality: clamps, caps, filters
        System.Text.Json.Nodes.JsonObject J(string json) => System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
        var p0 = new PersonalityState();
        var small = Personality.Apply(J("{\"deltas\":{\"verbosity\":-0.5}}"), p0);
        Check("implicit delta capped at 0.05", Math.Abs(small.State.Traits["verbosity"] - 0.35) < 0.001);
        var loud = Personality.Apply(J("{\"deltas\":{\"playfulness\":0.9},\"explicit\":true,\"formal\":true}"), p0);
        Check("explicit delta capped at 0.2 + formal", Math.Abs(loud.State.Traits["playfulness"] - 0.6) < 0.001 && loud.State.Formal);
        var drift = p0.Clone(); drift.Traits["energy"] = 0.79;
        Check("implicit drift stays within preset ±0.3", Math.Abs(Personality.Apply(J("{\"deltas\":{\"energy\":0.05}}"), drift).State.Traits["energy"] - 0.8) < 0.001);
        Check("traits clamp to 0…1", Personality.Apply(J("{\"deltas\":{\"warmth\":0.2},\"explicit\":true}"), p0).State.Traits["warmth"] <= 1);
        Check("bad tune JSON rejected", Personality.Parse("음… 잘 모르겠어", p0) == null && Personality.Apply(J("{\"facts\":[]}"), p0) == null);
        var many = new System.Text.Json.Nodes.JsonArray(Enumerable.Range(1, 30).Select(i => (System.Text.Json.Nodes.JsonNode)$"좋아하는 것 {i}").ToArray());
        Check("facts capped at 20", Personality.Apply(new System.Text.Json.Nodes.JsonObject { ["deltas"] = new System.Text.Json.Nodes.JsonObject(), ["facts"] = many }, p0).State.Facts.Count == 20);
        var leaky = Personality.Apply(J("{\"deltas\":{},\"facts\":[\"공룡을 좋아해\",\"비밀번호는 1234\",\"전화 010-1234-5678\",\"우리 집 주소는 어디\",\"a@b.com\"]}"), p0);
        Check("sensitive facts filtered", leaky.State.Facts.Count == 1 && leaky.State.Facts[0] == "공룡을 좋아해");
        Check("prompt has friend rules", Personality.PromptSection(p0).Contains("좌표") && Personality.PromptSection(p0).Contains("반말"));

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
