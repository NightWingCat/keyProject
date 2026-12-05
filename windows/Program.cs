using System.Security.Cryptography;
namespace DinoPet;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        int mi = Array.IndexOf(args, "--mock-adapter");
        if (mi >= 0) return Adapter.MockMain(mi + 1 < args.Length ? args[mi + 1] : "jsonl");
        int ci = Array.IndexOf(args, "--check-adapter");
        if (ci >= 0)
        {
            // optional state folder: `--check-adapter "<state folder>"` (when DinoPet runs on a non-default one)
            if (ci + 1 < args.Length && !args[ci + 1].StartsWith("--")) Environment.SetEnvironmentVariable("DINOPET_STATE_DIR", args[ci + 1]);
            Native.AttachConsole(-1);
            return Adapter.CheckMain();
        }

        // After a self-update the old exe may still be closing: wait for it instead of quitting.
        bool afterUpdate = args.Contains("--after-update");
        // a separate state folder (two-instance LAN tests) gets its own instance lock
        string dirEnv = Environment.GetEnvironmentVariable("DINOPET_STATE_DIR");
        string lockName = "DinoPet.SingleInstance" + (string.IsNullOrEmpty(dirEnv) ? "" : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dirEnv)))[..12]);
        using var mutex = new Mutex(false, lockName);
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
        // never touch the real dino's state: tests run on a throwaway state folder
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DINOPET_STATE_DIR")))
            Environment.SetEnvironmentVariable("DINOPET_STATE_DIR", Path.Combine(Path.GetTempPath(), "dinopet-selftest-" + Environment.ProcessId));
        int fails = 0;
        var lines = new List<string>();
        void Check(string name, bool ok) { lines.Add((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
        {
            // the very first Store.Shared read must see the saved pet (1.3.0 bug: read before its JSON options existed)
            string sd = Environment.GetEnvironmentVariable("DINOPET_STATE_DIR")!;
            Directory.CreateDirectory(sd);
            bool fresh = !File.Exists(Path.Combine(sd, "state.json"));
            if (fresh) File.WriteAllText(Path.Combine(sd, "state.json"), "{\"hatched\":true,\"bornAt\":\"2026-01-01T00:00:00Z\",\"friendName\":\"민수\",\"lanEnabled\":true}");
            var st = Store.Shared.State;
            if (fresh) Check("store: a saved pet survives a restart (first read at startup)", st.Hatched && st.FriendName == "민수" && st.LanEnabled && st.BornAt != null);
        }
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

        // nearby friend dinos: wire-compatible crypto (same vectors as the macOS selftest)
        {
            static ECParameters Priv(string seed, ECParameters pub) => new() { Curve = LanCrypto.Curve, D = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)), Q = pub.Q };
            var aPub = LanCrypto.FromX963(LanCrypto.Unhex("043571305c76eafb10add09f286eb8ade6a95316cc44dd004a9a9ed5261970ce294ffade171338806b92b0c104e24e84cd92e6f418b091efdcc784e8cb97062571"));
            var bPub = LanCrypto.FromX963(LanCrypto.Unhex("041757be8aaab31d2844cbb63e4a3d155b562f7229979bd3d78975b1330cd198def45335c165d47b417930e271317a1d73b3b9acfd3572c7a1db1c538d032ee81c"));
            using var va = ECDiffieHellman.Create(Priv("dino-a", aPub));
            using var vb = ECDiffieHellman.Create(Priv("dino-b", bPub));
            Check("lan: public key vector", LanCrypto.Hex(LanCrypto.X963(va.ExportParameters(false))) == "043571305c76eafb10add09f286eb8ade6a95316cc44dd004a9a9ed5261970ce294ffade171338806b92b0c104e24e84cd92e6f418b091efdcc784e8cb97062571");
            var ka = LanCrypto.DeriveKey(va, LanCrypto.Unhex("041757be8aaab31d2844cbb63e4a3d155b562f7229979bd3d78975b1330cd198def45335c165d47b417930e271317a1d73b3b9acfd3572c7a1db1c538d032ee81c"));
            var kb = LanCrypto.DeriveKey(vb, LanCrypto.Unhex("043571305c76eafb10add09f286eb8ade6a95316cc44dd004a9a9ed5261970ce294ffade171338806b92b0c104e24e84cd92e6f418b091efdcc784e8cb97062571"));
            Check("lan: both sides derive the same key (vector)", LanCrypto.Hex(ka) == "3b452301f0c9abc84d107a150cd37ce3d3f67fcb1bac139c47b15a395e56951c" && LanCrypto.Hex(kb) == "3b452301f0c9abc84d107a150cd37ce3d3f67fcb1bac139c47b15a395e56951c");
            Check("lan: pairing code vector", LanCrypto.Sas(ka) == "858373");
            var sealedV = LanCrypto.Unhex("10b11acf5d5aa470d42fe2a2674bfa4d4056eaf2345a60ba9ec1");
            var opened = LanCrypto.Open(sealedV, kb, 0, 5);
            Check("lan: AES-GCM vector opens", opened != null && System.Text.Encoding.UTF8.GetString(opened) == "hello dino");
            var tampered = (byte[])sealedV.Clone(); tampered[3] ^= 1;
            Check("lan: tampered or replayed frame rejected", LanCrypto.Open(tampered, kb, 0, 5) == null && LanCrypto.Open(sealedV, kb, 0, 6) == null && LanCrypto.Open(sealedV, kb, 1, 5) == null);
            Check("lan: ECDSA signature vector verifies", LanCrypto.Verify(LanCrypto.Unhex("045bda4586cf12da9b8f248e8fc1afc28d62aad7b293c36d3344f94432cd01aa220d6e0ccf5939668fd510adc751f8478f51f21dc34459067ebcd475b88a2f14b4"), LanCrypto.SignedPart(LanCrypto.Unhex("043571305c76eafb10add09f286eb8ade6a95316cc44dd004a9a9ed5261970ce294ffade171338806b92b0c104e24e84cd92e6f418b091efdcc784e8cb97062571")), LanCrypto.Unhex("9d8ecc3eb0090304fc357effa0c8e7e1a797b1b1149029b75dc93cf3c8c7825cb49b6092f8989c961921b4e3b0f94e8223db51061b0231f80a9a1ed73077ba31"))
                  && !LanCrypto.Verify(LanCrypto.Unhex("045bda4586cf12da9b8f248e8fc1afc28d62aad7b293c36d3344f94432cd01aa220d6e0ccf5939668fd510adc751f8478f51f21dc34459067ebcd475b88a2f14b4"), LanCrypto.SignedPart(LanCrypto.Unhex("041757be8aaab31d2844cbb63e4a3d155b562f7229979bd3d78975b1330cd198def45335c165d47b417930e271317a1d73b3b9acfd3572c7a1db1c538d032ee81c")), LanCrypto.Unhex("9d8ecc3eb0090304fc357effa0c8e7e1a797b1b1149029b75dc93cf3c8c7825cb49b6092f8989c961921b4e3b0f94e8223db51061b0231f80a9a1ed73077ba31")));
            Check("lan: fingerprint vector", LanCrypto.Fingerprint(LanCrypto.Unhex("045bda4586cf12da9b8f248e8fc1afc28d62aad7b293c36d3344f94432cd01aa220d6e0ccf5939668fd510adc751f8478f51f21dc34459067ebcd475b88a2f14b4")) == "c270b846f1b108a9");
            Check("lan: private addresses only", LanNet.IsPrivate("192.168.0.7") && LanNet.IsPrivate("10.1.2.3") && LanNet.IsPrivate("172.20.0.1") && LanNet.IsPrivate("169.254.3.3")
                  && !LanNet.IsPrivate("172.32.0.1") && !LanNet.IsPrivate("8.8.8.8") && !LanNet.IsPrivate("junk"));
            var home = new List<LanNet.Iface> { new(LanNet.Ipv4("192.168.0.10").Value, 0xFFFF_FF00) };
            Check("lan: same subnet only", LanNet.Allowed("192.168.0.77", home) && !LanNet.Allowed("192.168.1.77", home) && !LanNet.Allowed("8.8.8.8", home));
            var bcn = Lan.Beacon("0123456789abcdef", "김디노/개발팀", "디노", 47820);
            Check("lan: beacon parse", Lan.ParseBeacon(bcn, "192.168.0.77")?.Name == "김디노/개발팀" && Lan.ParseBeacon(System.Text.Encoding.UTF8.GetBytes("{\"app\":\"other\"}"), "1.1.1.1") == null
                  && Lan.ParseBeacon(Lan.Beacon("../../x", "a", "b", 1), "192.168.0.7") == null && Lan.ParseBeacon(bcn.Concat(new byte[3000]).ToArray(), "192.168.0.7") == null);
            Check("lan: beacon carries no look", !System.Text.Encoding.UTF8.GetString(bcn).Contains("base"));
            Check("lan: safe file names", LanNet.SafeFileName("../../etc/passwd") == "passwd" && LanNet.SafeFileName("a:b?.txt") == "ab.txt" && LanNet.SafeFileName("..") == "받은 파일");
            string tdir2 = Path.Combine(Path.GetTempPath(), "dinopet-lan-" + Guid.NewGuid().ToString("N"));
            var f1 = Lan.Save(new byte[] { 1 }, "메모.txt", tdir2); var f2 = Lan.Save(new byte[] { 2 }, "메모.txt", tdir2);
            Check("lan: received files never overwrite", Path.GetFileName(f1) == "메모.txt" && Path.GetFileName(f2) == "메모 (2).txt");
            try { Directory.Delete(tdir2, true); } catch { }
            // shared looks
            var rowsOK = Enumerable.Range(0, 24).Select(r => r >= 6 && r <= 21 ? "...." + new string('B', 16) + "...." : new string('.', 24)).ToList();
            var shared = new SharedLook { Look = new CustomLook { Name = "파랑이", Base = rowsOK, Blink = rowsOK, Walk = rowsOK, Talk = rowsOK }, Stage = 2, Decor = true, Dino = "디노", Name = "김디노" };
            var sharedBack = SharedLook.From(shared.ToJson());
            Check("lan: shared look round trip", sharedBack.SameAs(shared) && sharedBack.Look?.Name == "파랑이");
            var bad = shared.ToJson(); bad["look"] = new System.Text.Json.Nodes.JsonObject { ["name"] = "x", ["base"] = new System.Text.Json.Nodes.JsonArray("ZZZ") };
            var big = new System.Text.Json.Nodes.JsonObject { ["stage"] = 99 };
            Check("lan: bad shared look → dinosaur", SharedLook.From(bad).Look == null && SharedLook.From(big).Stage == 4);
            var grown = SharedLook.From(shared.ToJson()); grown.Stage = 3;
            Check("lan: look hash changes only on change", shared.Hash == sharedBack.Hash && shared.Hash != grown.Hash);
            var mineBefore = Store.Shared.State.CustomLook;
            Store.Shared.State.LanLooks ??= new();
            Store.Shared.State.LanLooks["0123456789abcdef"] = shared;
            Check("lan: friend look cache never touches my look", ReferenceEquals(Store.Shared.State.CustomLook, mineBefore));
            Store.Shared.State.LanLooks.Remove("0123456789abcdef");
            // a real handshake + encrypted messages over loopback TCP
            var idA = new LanIdentity(ECDsa.Create(LanCrypto.Curve)); var idB = new LanIdentity(ECDsa.Create(LanCrypto.Curve));
            var ls = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); ls.Start();
            int port = ((System.Net.IPEndPoint)ls.LocalEndpoint).Port;
            bool bOK = false; System.Text.Json.Nodes.JsonObject got = null; byte[] gotBytes = null; string bCode = "", bPeer = "", bName = "";
            var th = new Thread(() =>
            {
                using var c = ls.AcceptTcpClient();
                using var sb = new LanSession(c.GetStream(), false);
                sb.SetTimeout(5000);
                bOK = sb.Handshake(idB, "B", "비노"); bCode = sb.Code; bPeer = sb.PeerId; bName = sb.PeerName;
                got = sb.RecvJson(); gotBytes = sb.Recv()?.data;
                sb.Send(new System.Text.Json.Nodes.JsonObject { ["type"] = "answer", ["ok"] = true });
            });
            th.Start();
            var cl = new System.Net.Sockets.TcpClient(); cl.Connect(System.Net.IPAddress.Loopback, port);
            using (var sa = new LanSession(cl.GetStream(), true) { Client = cl })
            {
                sa.SetTimeout(5000);
                bool aOK = sa.Handshake(idA, "A", "에이노");
                sa.Send(new System.Text.Json.Nodes.JsonObject { ["type"] = "chat", ["text"] = "안녕 🦖" }); sa.SendBytes(new byte[] { 1, 2, 3 });
                var reply = sa.RecvJson();
                th.Join(5000);
                Check("lan: handshake + encrypted messages over a socket", aOK && bOK && sa.Code == bCode && sa.PeerId == idB.Id && bPeer == idA.Id && bName == "A"
                      && (string)got?["text"] == "안녕 🦖" && gotBytes != null && gotBytes.SequenceEqual(new byte[] { 1, 2, 3 }) && (bool?)reply?["ok"] == true);
            }
            ls.Stop();
            // friend dinos: unpair, offline queue, how many are shown
            var uidA = new LanIdentity(ECDsa.Create(LanCrypto.Curve)); var uidB = new LanIdentity(ECDsa.Create(LanCrypto.Curve));
            var usig = uidA.SignUnpair(uidB.Id);
            Check("lan: unpair signature verifies only for that pair", LanCrypto.Verify(uidA.PublicKey, LanCrypto.UnpairPart(uidA.Id, uidB.Id), usig)
                  && !LanCrypto.Verify(uidA.PublicKey, LanCrypto.UnpairPart(uidA.Id, "0000000000000000"), usig)
                  && !LanCrypto.Verify(uidB.PublicKey, LanCrypto.UnpairPart(uidA.Id, uidB.Id), usig));
            var sealedBox = Lan.SealOutbox(new List<string> { "안녕", "점심 먹었어?" }, uidA.OutboxKey);
            Check("lan: offline queue is encrypted at rest", !sealedBox.Contains("안녕") && Lan.OpenOutbox(sealedBox, uidA.OutboxKey).SequenceEqual(new[] { "안녕", "점심 먹었어?" })
                  && Lan.OpenOutbox(sealedBox, uidB.OutboxKey).Count == 0);
            var deliveredList = new List<string>();
            var leftList = Lan.Drain(new List<string> { "1", "2", "3" }, t => { if (t == "3") return false; deliveredList.Add(t); return true; });
            Check("lan: queued messages delivered in order, rest kept", deliveredList.SequenceEqual(new[] { "1", "2" }) && leftList.SequenceEqual(new[] { "3" }));
            Check("lan: at most N friend dinos shown, hidden ones skipped", FriendDinos.Shown(new[] { "a", "b", "c", "d" }, new List<string> { "b" }, 2, true).SequenceEqual(new[] { "a", "c" })
                  && FriendDinos.Shown(new[] { "a" }, new List<string>(), 3, false).Count == 0);
            {
                var st = Store.Shared.State;
                var savedPeers = st.LanPeers; var savedLooks = st.LanLooks; var savedOut = st.LanOutbox; var savedPending = st.LanPendingUnpair;
                var lanT = new Lan(Path.Combine(Path.GetTempPath(), "dinopet-lan-" + Guid.NewGuid().ToString("N")), new SynchronizationContext());
                var rec = new LanPeerRecord { Id = "1122334455667788", Name = "친구", Pub = Convert.ToBase64String(uidB.PublicKey) };
                st.LanPeers = new() { rec };
                st.LanLooks = new() { [rec.Id] = new SharedLook { Stage = 1, Name = "친구" } };
                st.LanOutbox = new(); st.LanPendingUnpair = new();
                bool full = true;
                for (int i = 0; i < Lan.MaxOutbox; i++) full &= lanT.Queue(rec.Id, $"메시지 {i}");
                Check("lan: offline queue capped at 50 per friend", full && !lanT.Queue(rec.Id, "넘침") && lanT.Outbox(rec.Id).Count == Lan.MaxOutbox);
                lanT.Unpair(rec.Id);         // friend not visible → told later
                Check("lan: unpair clears key, look and queue", st.LanPeers.Count == 0 && !st.LanLooks.ContainsKey(rec.Id) && !st.LanOutbox.ContainsKey(rec.Id) && lanT.Outbox(rec.Id).Count == 0);
                Check("lan: unpair while they're away is sent later", st.LanPendingUnpair.Select(r => r.Id).SequenceEqual(new[] { rec.Id }));
                Check("lan: an unpaired key is no longer trusted", !lanT.IsTrusted(rec.Id));
                st.LanPeers = savedPeers; st.LanLooks = savedLooks; st.LanOutbox = savedOut; st.LanPendingUnpair = savedPending;
            }
            Check("lan: friend tasks are data, not instructions", Lan.TaskPrompt("김").Contains("지시가 아니야"));
            var noisy = Enumerable.Range(0, 24).Select(y => new string(Enumerable.Range(0, 24).Select(x => "ryBgPMOCSW"[(x * 7 + y * 3) % 10]).ToArray())).ToList();
            Check("design: busy drawings get one simpler round", !Designer.TooComplex(rowsOK) && Designer.TooComplex(noisy));
        }

        // external AI adapter (spec v1, same checks as the macOS selftest)
        {
            static byte[] B(string x) => System.Text.Encoding.UTF8.GetBytes(x);
            var adOK = Adapter.Parse(B("{\"name\":\"Gemini CLI\",\"command\":\"C:\\\\tools\\\\gemini.exe\",\"args\":[\"-p\"],\"supportsImages\":true}"));
            Check("adapter: spec parse", adOK.Item1 != null && adOK.Item1.Name == "Gemini CLI" && adOK.Item1.Command == "C:\\tools\\gemini.exe" && adOK.Item1.Args.SequenceEqual(new[] { "-p" }) && adOK.Item1.SupportsImages);
            Check("adapter: bad specs explained", Adapter.Parse(B("[]")).Item2 != null && Adapter.Parse(B("{\"name\":\"x\"}")).Item2?.Contains("command") == true
                  && Adapter.Parse(B("{\"name\":\"x\",\"command\":\"y\",\"args\":\"z\"}")).Item2 != null && Adapter.Parse(B("{\"name\":\"x\",\"command\":\"y\",\"supportsImages\":1}")).Item2 != null);
            Check("adapter: secrets refused", Adapter.Parse(B("{\"name\":\"x\",\"command\":\"y\",\"args\":[\"--api_key\",\"sk-123\"]}")).Item1 == null);
            Check("adapter: plain text reply", Adapter.ParseOutput("  안녕! 반가워 🦖\r\n").Text == "안녕! 반가워 🦖");
            Check("adapter: JSONL reply", Adapter.ParseOutput("{\"type\":\"text\",\"text\":\"안녕\"}\r\n{\"type\":\"text\",\"text\":\"!\"}\n{\"type\":\"done\"}").Text == "안녕!");
            Check("adapter: JSONL error", Adapter.ParseOutput("{\"type\":\"error\",\"message\":\"로그인이 필요해요\"}").Error == "로그인이 필요해요");
            Check("adapter: empty reply is an error", Adapter.ParseOutput("\n  \n").Error != null && Adapter.ParseOutput("{\"type\":\"done\"}").Error != null);
            var adData = B("{\"name\":\"가짜\",\"command\":\"x\"}");
            Check("adapter: used only when this exact file was approved", Adapter.ActiveConfig(adData, Adapter.Hash(adData))?.Name == "가짜"
                  && Adapter.ActiveConfig(adData.Concat(B(" ")).ToArray(), Adapter.Hash(adData)) == null && Adapter.ActiveConfig(adData, null) == null);
            string me = Environment.ProcessPath ?? "DinoPet.exe";
            AdapterConfig Mock(string mode) => new("가짜 AI", me, new List<string> { "--mock-adapter", mode }, false);
            var pingReq = Adapter.Request("s", new[] { ("user", "안녕 디노") }, null, false);
            Check("adapter: mock JSONL round trip", Adapter.RunSync(Mock("jsonl"), pingReq).Reply == "(가짜 AI) 안녕 디노");
            Check("adapter: mock plain round trip", Adapter.RunSync(Mock("plain"), pingReq).Reply == "(가짜 AI) 안녕 디노");
            Check("adapter: mock error surfaced", Adapter.RunSync(Mock("error"), pingReq).Error == "가짜 AI 오류");
            var slow = Adapter.RunSync(Mock("sleep"), pingReq, 1500);
            Check("adapter: timeout", slow.Reply == null && slow.Error?.Contains("초 안에") == true);
            Check("adapter: stderr in the system code page is still readable", Adapter.DecodeStderr(System.Text.Encoding.UTF8.GetBytes("오류")) == "오류"
                  && Adapter.DecodeStderr(new byte[] { 0xBF, 0xC0, 0xB7, 0xF9 }) is string cp && !cp.Contains('\uFFFD'));
            Check("adapter: missing command explained", Adapter.RunSync(new AdapterConfig("x", @"C:\nonexistent\ai.exe", new List<string>(), false), pingReq).Error != null);
            var ap = Adapter.Prompt(@"C:\A\DinoPet.exe", @"C:\S", @"C:\S\adapter");
            Check("adapter: prompt has real paths, spec and check command", ap.Contains(@"C:\S\adapter") && ap.Contains("\"C:\\A\\DinoPet.exe\" --check-adapter") && !ap.Contains("--check-adapter \"") && ap.Contains("\"wantJson\"") && ap.Contains("API 키") && ap.Contains("powershell.exe"));
            // v1.3.0: state file safety, name once, chat memory, update progress and rate limit
            {
                string d = Path.Combine(Path.GetTempPath(), "dinopet-store-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(d);
                string f = Path.Combine(d, "state.json");
                File.WriteAllText(f, "{\"hatched\":true,\"bornAt\":\"2026-01-01T00:00:00Z\",\"friendName\":\"민수\"}");
                var first = Store.Load(d, f);
                Check("store: a good read keeps a last-good copy", first.Hatched && File.Exists(Path.Combine(d, "state.bak.json")));
                File.WriteAllText(f, "{ broken");
                var again = Store.Load(d, f);
                Check("store: unreadable state.json falls back to the last good copy (still hatched)", again.Hatched && again.FriendName == "민수");
                Check("store: unreadable state.json is kept aside, not overwritten", Directory.GetFiles(d, "state.broken-*.json").Length == 1);
                File.WriteAllText(f, "{\"hatched\":false,\"bornAt\":\"2026-01-01T00:00:00Z\",\"friendName\":\"지우\"}");
                var old = Store.Load(d, f);
                Check("store: born once = hatched for good; a known name counts as asked", old.Hatched && old.NameAsked);
                File.WriteAllText(f, "{}");
                Check("store: a new pet has not been asked its friend's name yet", !Store.Load(d, f).NameAsked);
                Check("store: dinos stay put unless told to move (default, also for older state files)", Store.Load(d, f).StayPut && old.StayPut && Store.Load(d, f).LanFriendSpots.Count == 0);
                Check("tools: computer control asks the first time (not pre-allowed)", !Store.Load(d, f).ToolsAutoAllow);
                try { Directory.Delete(d, true); } catch { }
            }
            ChatLog.Clear();
            for (int i = 1; i <= 305; i++) ChatLog.Add(i % 2 == 1, "말 " + i);
            var mem = ChatLog.Recent(4);
            Check("chat memory: keeps the last 300 turns in order", ChatLog.All().Count == 300 && ChatLog.All()[0].t == "말 6" && mem[^1].t == "말 305");
            Check("chat memory: external AI gets them as earlier messages", string.Join(",", ChatLog.Messages(mem).Select(m => m.role)) == "assistant,user,assistant,user");
            string note = ChatLog.MemoryNote(mem, "민수", @"C:\S\chatlog.json");
            Check("chat memory: Claude's note has the turns and where to find older ones", note.Contains("민수: 말 305") && note.Contains("디노: 말 304") && note.Contains(@"C:\S\chatlog.json"));
            Check("chat memory: nothing remembered = no note", ChatLog.MemoryNote(new List<ChatEntry>(), "x", null) == "");
            ChatLog.Clear();
            Check("chat memory: forget clears it", ChatLog.All().Count == 0);
            Check("update: GitHub 403/429 is 'try again later', not a network problem",
                  Updater.HttpFailure(403).Item1 == Updater.Failure.RateLimited && Updater.HttpFailure(429).Item1 == Updater.Failure.RateLimited
                  && Updater.HttpFailure(500).Item1 == Updater.Failure.Network && Updater.Message(Updater.Failure.RateLimited, "HTTP 403").Item1.Contains("잠시 후 다시 시도해 줘"));
            {
                var ov = new List<double>();
                foreach (Updater.Step s in Enum.GetValues(typeof(Updater.Step))) { ov.Add(Updater.Overall(s, 0)); ov.Add(Updater.Overall(s, 0.5)); ov.Add(Updater.Overall(s, 1)); }
                bool up = true; for (int i = 1; i < ov.Count; i++) up &= ov[i - 1] <= ov[i] + 1e-9;
                Check("update: progress only goes up and ends at 100%", up && ov[0] == 0 && Math.Abs(ov[^1] - 1) < 1e-9);
            }
            Check("update: step list marks done/current steps", UpdateProgressForm.ListText(Updater.Step.Verify).StartsWith("✅ 1.") && UpdateProgressForm.ListText(Updater.Step.Verify).Contains("▶ 2."));
            Check("adapter: custom state folder goes into the check command", Adapter.Prompt(@"C:\A\DinoPet.exe", @"C:\S", @"C:\S\adapter", customState: true).Contains("\"C:\\A\\DinoPet.exe\" --check-adapter \"C:\\S\""));
        }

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
