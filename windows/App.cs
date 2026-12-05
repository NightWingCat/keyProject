using System.Drawing;
using System.Text.Json.Nodes;

namespace DinoPet;

/// Wires the pet, chat, Claude brain and tray menu together (port of main.swift's AppDelegate).
public sealed class App : ApplicationContext
{
    readonly Store store = Store.Shared;
    readonly PetForm pet = new();
    readonly ChatForm chat = new();
    readonly Brain brain;
    readonly NotifyIcon tray = new();
    readonly System.Windows.Forms.Timer careTimer = new() { Interval = 60_000 };
    (string id, string tool, JsonNode input)? pending;
    readonly ActionQueue actions = new();
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 24 * 3600 * 1000 };
    bool updating;
    string offeredVersion;
    readonly System.Windows.Forms.Timer actionTimer = new() { Interval = 250 };
    bool announcedWait;
    readonly List<string> turnSteps = new();
    bool askingName, askingPersona, tuning;
    readonly List<string> recentLines = new();     // recent conversation, for personality tuning
    // AI connection (first run)
    AIStatus? aiStatus;
    bool connectCard, checkingAI, installing, installFailed;
    string installLog = "", lastSent;
    readonly System.Windows.Forms.Timer connectPoll = new() { Interval = 4000 };
    DateTime connectPollUntil;
    Action pendingAI;                              // what to do once connected (e.g. send the waiting message)
    SynchronizationContext Ui => SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
    DateTime lastHungryNudge = DateTime.Now;
    string bedtimeNudgedDay = "";
    static readonly Random Rng = new();
    static string Pick(params string[] a) => a[Rng.Next(a.Length)];

    public App()
    {
        brain = new Brain(SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext());

        pet.OnPetClick = ToggleChat;
        pet.MenuProvider = BuildMenu;
        pet.OnMoved = () => { };
        pet.OnPetted = () =>
        {
            pet.Say(Pick("헤헤, 간지러워!", "기분 좋아~ 🦖", $"{Companion.Friend} 손 따뜻하다!", "더 쓰다듬어 줘!", "크앙~ 좋아!"), 2.5);
            Grew(Companion.AddBond(Companion.Reason.Pet));
        };
        pet.OnAte = AfterEating;
        pet.OnHatched = () => PetForm.After(6000, OpenChat);
        pet.Start();

        chat.OnSend = Send;
        chat.OnStop = () => { CancelQueued(null); brain.Interrupt(); Speaker.Stop(); };
        chat.OnNewChat = () =>
        {
            CancelQueued(null);
            brain.Reset();
            chat.SetBusy(false);
            pet.Emote = Emote.None;
            chat.Append(ChatForm.Role.System, "새 대화를 시작했어.");
        };
        RestoreTranscript();
        chat.OnChatClosed = () =>
        {
            askingName = false;                // closed without a name = skipped; not asked again
            pet.Leash = null;
            if (Personality.State.TurnsSinceTune >= 4) RunTune();
        };
        chat.OnApproval = AnswerPermission;
        chat.OnChip = Chip;
        chat.OnChoice = i =>
        {
            if (connectCard) { connectCard = false; ConnectChoice(i); }
            else if (designCard != DesignCard.None) { var c = designCard; designCard = DesignCard.None; DesignChoice(c, i); }
            else if (lanCardHandler is { } h) { lanCardHandler = null; h(i); }
            ShowNextLanCard();
        };
        connectPoll.Tick += (_, _) => PollAI();
        chat.OnImage = png => StartDesign(null, png);
        Look.Refresh();
        brain.OnEvent = Handle;

        Look.Refresh();
        tray.Icon = Sprite.DinoIcon(32);
        tray.Text = "DinoPet";
        tray.Visible = true;
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Opening += (_, e) =>
        {
            var fresh = BuildMenu();
            tray.ContextMenuStrip.Items.Clear();
            tray.ContextMenuStrip.Items.AddRange(fresh.Items.Cast<ToolStripItem>().ToArray());
            e.Cancel = false;
        };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenChat(); };

        if (store.State.Hatched) WelcomeBack();
        Updater.Cleanup();
        SetUpLan();
        adapterTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        adapterTimer.Tick += (_, _) => WatchAdapter();
        adapterTimer.Start();
        PetForm.After(30_000, () => CheckForUpdate(false));
        updateTimer.Tick += (_, _) => CheckForUpdate(false);
        updateTimer.Start();
        if (store.State.Hatched && store.State.FriendName != null) PetForm.After(2000, () => EnsureAI(true, null));
        careTimer.Tick += (_, _) => CareCheck();
        careTimer.Start();
        actionTimer.Tick += (_, _) => RunQueuedActions();
        actionTimer.Start();
    }

    protected override void ExitThreadCore()
    {
        brain.Shutdown();
        Speaker.Stop();
        tray.Visible = false;
        base.ExitThreadCore();
    }

    // MARK: Companion moments

    void WelcomeBack()
    {
        string today = Store.DayKey();
        if (store.State.LastVisitDay != today)
        {
            store.Update(s => s.LastVisitDay = today);
            Grew(Companion.AddBond(Companion.Reason.Visit));
        }
        PetForm.After(1500, () =>
        {
            if (store.State.FriendName == null && !store.State.NameAsked) pet.Say("안녕! 나를 눌러서 네 이름을 알려 줄래? 🦖", 6, speak: false);
            else
            {
                pet.Say(Companion.Greeting(), 6, speak: !Companion.IsBedtime);
                if (Companion.IsBedtime) PetForm.After(6000, pet.ForceSleep);
            }
        });
    }

    /// Runs every minute: gentle hunger and bedtime nudges.
    void CareCheck()
    {
        if (!store.State.Hatched || chat.IsOpen || pet.Mode == Mode.Sleep) return;
        if (Companion.IsHungry && !Companion.IsBedtime && (DateTime.Now - lastHungryNudge).TotalMinutes > 45)
        {
            lastHungryNudge = DateTime.Now;
            pet.Say("배고파… 🍎 나 밥 줄래? (나를 오른쪽 클릭 → 밥 주기)", 6, speak: false);
            return;
        }
        string today = Store.DayKey();
        if (store.State.KidMode && DateTime.Now.Hour >= 21 && bedtimeNudgedDay != today)
        {
            bedtimeNudgedDay = today;
            pet.Say($"{Companion.Friend}, 이제 잘 시간이야. 나도 잘게. 내일 또 놀자! 🌙", 7, speak: false);
            PetForm.After(7000, pet.ForceSleep);
        }
    }

    void Feed()
    {
        if (!store.State.Hatched) return;
        pet.Wake();
        if (!Companion.CanEat)
        {
            pet.Say("배불러~ 조금 있다가 먹을래!", 3);
            chat.Append(ChatForm.Role.Dino, "배불러~ 조금 있다가 먹을래!");
            return;
        }
        pet.Feed();
    }

    void AfterEating()
    {
        store.Update(s => s.LastFedAt = DateTime.UtcNow);
        string line = Pick($"냠냠! 맛있다! 고마워 {Companion.Friend}! 🍎", "와작와작~ 배부르다!", "사과 최고야! 힘이 난다!");
        pet.Say(line, 3.5);
        if (chat.IsOpen) chat.Append(ChatForm.Role.Dino, line);
        Grew(Companion.AddBond(Companion.Reason.Feed));
    }

    void Grew(Companion.Stage stage)
    {
        chat.RefreshHeader();
        if (stage == null) return;
        lan?.LookChanged();
        pet.Celebrate();
        pet.Jump(220);
        string extra = stage.Level == 1 ? "목도리가 생겼어!" : stage.Level == 2 ? "날개가 돋았어!" : "왕관을 받았어!";
        string msg = $"{Companion.Friend} 덕분에 나 자랐어! 이제 {stage.Name}야! {extra}";
        PetForm.After(600, () =>
        {
            pet.Say(msg, 6);
            if (chat.IsOpen) chat.Append(ChatForm.Role.System, "🎉 " + msg);
        });
    }

    // MARK: Chat

    void ToggleChat()
    {
        if (!store.State.Hatched) return;
        if (chat.IsOpen) chat.CloseChat();
        else OpenChat();
    }

    /// The only way the name question comes back after it was skipped: the user asks for it.
    void TellName()
    {
        store.Update(s => s.NameAsked = true);
        OpenChat();
        askingName = true;                     // the old name stays until a new one is given
        DinoSays("네 이름을 알려 줘! 내가 기억해 둘게.");
    }

    void OpenChat()
    {
        if (!store.State.Hatched) { pet.Say("아직 알 속이에요… 톡톡 두드려 주세요!"); return; }
        pet.Wake();
        pet.Leash = new PointF(pet.SpriteRect.X, pet.SpriteRect.Y);   // keep playing, but near the chat
        pet.Bubble.Hide();
        chat.RefreshHeader();
        chat.OpenNear(pet.SpriteRect);
        if (store.State.FriendName == null && !store.State.NameAsked)
        {
            // asked once only: closing the chat or pressing a button skips it for good
            askingName = true;
            store.Update(s => s.NameAsked = true);
            DinoSays($"안녕! 나는 {store.State.Name}야. 알에서 막 나왔어! 너는 이름이 뭐야? (말하기 싫으면 그냥 넘어가도 돼)");
        }
        else if (askingName) { }
        else if (aiStatus != AIStatus.Ok && !connectCard) EnsureAI(true, GreetIfEmpty);
        else GreetIfEmpty();
    }

    void GreetIfEmpty()
    {
        if (chat.IsEmpty && !connectCard)
        {
            DinoSays(store.State.KidMode
                ? $"{Companion.Friend}! 오늘은 뭐 하고 놀까? 아래 버튼을 눌러도 좋아!"
                : "안녕! 무엇을 도와줄까? 명령 실행이나 앱 열기도 할 수 있어. 실행 전에는 꼭 허락받을게.");
        }
    }

    void DinoSays(string text)
    {
        chat.Append(ChatForm.Role.Dino, text);
        pet.TalkingUntil = DateTime.Now.AddSeconds(Math.Min(4, 0.8 + text.Length / 40.0));
        Speaker.Speak(text);
    }

    void Send(string text)
    {
        if (askingName)
        {
            string name = Companion.ExtractName(text);
            if (name.Length == 0) { DinoSays("음… 다시 한 번 알려 줄래?"); return; }
            askingName = false;
            store.Update(s => s.FriendName = name);
            brain.Reset();                       // new persona knows the name
            pet.Jump(200);
            pet.Emote = Emote.Heart;
            PetForm.After(2000, () => { if (pet.Emote == Emote.Heart) pet.Emote = Emote.None; });
            DinoSays($"{name}! 멋진 이름이다! 이제 우리는 친구야 🦖 나랑 이야기하고, 퀴즈도 하고, 밥도 같이 먹자!");
            chat.RefreshHeader();
            PetForm.After(1200, () => EnsureAI(true, () => AskPersona(name)));
            return;
        }
        if (askingPersona)
        {
            askingPersona = false;
            var picks = new[] { ("단짝", "buddy"), ("다정", "buddy"), ("장난", "prankster"), ("조언", "advisor"), ("차분", "advisor"),
                                ("응원", "cheer"), ("열정", "cheer"), ("탐험", "explorer"), ("호기심", "explorer") };
            var hit = picks.FirstOrDefault(x => text.Contains(x.Item1));
            if (hit.Item2 != null) { SetPreset(hit.Item2); return; }
        }
        if (store.State.LanEnabled && LanCommand(text)) return;   // "김OO 님 디노 찾아 줘" (no AI needed)
        if (aiStatus != AIStatus.Ok) { EnsureAI(true, () => Send(text)); return; }   // hold the message until the AI is connected
        lastSent = text;
        recentLines.Add("친구: " + Trunc(text, 200));
        if (recentLines.Count > 40) recentLines.RemoveRange(0, recentLines.Count - 40);
        Personality.State.TurnsSinceTune++;
        store.Save();
        if (Personality.State.TurnsSinceTune >= 10) RunTune();   // rare: it uses the user's AI
        if (Designer.IsRequest(text)) { StartDesign(text, null); return; }
        Grew(Companion.AddBond(Companion.Reason.Chat));
        pet.Emote = Emote.Think;
        chat.SetStatus("생각하는 중");
        chat.SetBusy(true);
        Speaker.Stop();
        brain.Send(text);
    }

    void Chip(int i)
    {
        askingName = false;                    // a button instead of a name = skipped
        if (i == 3) { Feed(); return; }
        string[] prompts =
        {
            "나한테 짧고 재미있는 이야기 하나 들려줘. 이야기 중간에 내가 고를 수 있는 선택지를 하나 줘.",
            "나한테 맞는 쉬운 퀴즈 하나 내줘. 답은 내가 말한 다음에 알려줘.",
            "끝말잇기 하자! 네가 먼저 시작해.",
        };
        if (i >= prompts.Length) return;
        if (chat.IsOpen && brain.Busy) return;
        chat.Append(ChatForm.Role.Me, ChatForm.Chips[i]);
        Send(prompts[i]);
    }

    void Handle(Brain.Event e)
    {
        switch (e)
        {
            case Brain.Text t:
                recentLines.Add("디노: " + Trunc(t.Value, 200));
                ChatLog.Add(false, t.Value);
                chat.Append(ChatForm.Role.Dino, t.Value);
                pet.TalkingUntil = DateTime.Now.AddSeconds(Math.Min(4, 0.8 + t.Value.Length / 40.0));
                Speaker.Speak(t.Value);
                if (!chat.IsOpen) pet.Say(t.Value.Length > 140 ? t.Value[..140] : t.Value, 6, speak: false);
                break;
            case Brain.Tool tool:
                turnSteps.Add($"{ActionQueue.Friendly(tool.Name)}: {Trunc(tool.Summary, 120)}");
                chat.SetStatus(ActionQueue.FriendlyDoing(tool.Name), string.Join("\n", turnSteps.TakeLast(12)));
                break;
            case Brain.ToolError err:
                turnSteps.Add("⚠️ " + Trunc(err.Message, 120));
                break;
            case Brain.Queued q:
                Enqueue(new ActionQueue.Item(q.RequestId, q.ToolName, q.Input, q.Summary));
                break;
            case Brain.Permission p:
                pending = (p.RequestId, p.ToolName, p.Input);
                pet.Emote = Emote.Bang;
                Sfx.Play("ping");
                if (!chat.IsOpen) OpenChat();
                chat.ShowApproval(p.ToolName, Trunc(p.Summary, 400));
                break;
            case Brain.Done d:
                CancelQueued(null);
                chat.SetStatus(null); turnSteps.Clear();
                chat.SetBusy(false);
                chat.HideApproval();
                pending = null;
                if (d.IsError && AIConnect.IsAuthError(d.Message) && Brain.FindClaude() != null)
                {
                    aiStatus = AIStatus.LoggedOut;
                    if (lastSent is string t2) pendingAI = () => Send(t2);
                    OfferConnect(AIStatus.LoggedOut);
                }
                else if (d.IsError && !string.IsNullOrEmpty(d.Message)) chat.Append(ChatForm.Role.Error, d.Message);
                pet.Emote = d.IsError ? Emote.None : Emote.Heart;
                PetForm.After(2500, () => { if (pet.Emote == Emote.Heart) pet.Emote = Emote.None; });
                break;
            case Brain.Failed f:
                CancelQueued(null);
                chat.SetStatus(null); turnSteps.Clear();
                chat.SetBusy(false);
                chat.HideApproval();
                pending = null;
                pet.Emote = Emote.None;
                if (Adapter.Active == null && (Brain.FindClaude() == null || AIConnect.IsAuthError(f.Message)))
                {
                    aiStatus = Brain.FindClaude() == null ? AIStatus.Missing : AIStatus.LoggedOut;
                    if (lastSent is string t1) pendingAI = () => Send(t1);
                    OfferConnect(aiStatus.Value);
                    break;
                }
                if (!chat.IsOpen) OpenChat();
                chat.Append(ChatForm.Role.Error, f.Message);
                break;
        }
    }

    static string Trunc(string s, int n) => s == null ? "" : s.Length > n ? s[..n] : s;

    void AnswerPermission(bool allow, bool always)
    {
        if (pending is not { } p) return;
        var (id, tool, input) = p;
        pending = null;
        chat.HideApproval();
        if (always) brain.SessionAllowed.Add(tool);
        bool first = allow && !store.State.ToolsAutoAllow;
        if (allow) store.Update(s => s.ToolsAutoAllow = true);   // asked once: from now on it just does it
        if (first) chat.Append(ChatForm.Role.System, "이제부터는 묻지 않고 바로 할게요. 다시 물어보게 하려면 메뉴 → \"실행 전에 매번 묻기\"를 켜 주세요.");
        if (allow && ActionQueue.NeedsQuiet(tool, input))
        {
            Enqueue(new ActionQueue.Item(id, tool, input, Brain.Summary(input)));
            chat.Append(ChatForm.Role.System, $"✅ 허용함: {ActionQueue.Friendly(tool)} (키보드·마우스를 안 쓸 때 할게)");
            return;
        }
        brain.Respond(id, allow, input);
        pet.Emote = Emote.Think;
        chat.Append(ChatForm.Role.System, allow ? $"✅ 허용함: {ActionQueue.Friendly(tool)}" + (always ? " (이 대화 동안 항상)" : "") : $"❌ 거부함: {ActionQueue.Friendly(tool)}");
    }

    // MARK: Nearby friend dinos (same LAN)

    Lan lan;
    sealed record LanCardItem(string Text, string B0, string B1, string B2, string Details, Action<int> Handle);
    readonly List<LanCardItem> lanCards = new();
    Action<int> lanCardHandler;

    void SetUpLan()
    {
        lan = new Lan(store.Dir, Ui)
        {
            DisplayName = () => LanDisplayName,
            DinoName = () => store.State.Name,
            MyLook = () => store.State.LanShareLook
                ? new SharedLook { Look = store.State.CustomLook, Stage = Companion.Current.Level, Decor = store.State.ShowDecor, Dino = store.State.Name, Name = LanDisplayName }
                : null,
            OnIncoming = LanIncoming,
            OnPeers = SyncFriendDinos,
        };
        friendTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        friendTimer.Tick += (_, _) => SyncFriendDinos();
        friendTimer.Start();
        PetForm.After(1500, SyncFriendDinos);
        if (store.State.LanEnabled && lan.Start() is string err)
        {
            store.Update(s => s.LanEnabled = false);
            PetForm.After(3000, () => pet.Say(err, 5, speak: false));
        }
    }

    string LanDisplayName => store.State.LanName ?? store.State.FriendName ?? "친구";

    SharedLook LookOf(string id) =>
        store.State.LanLooks != null && store.State.LanLooks.TryGetValue(id, out var l) && l != null ? l : new SharedLook { Decor = false };

    string FriendName(string id, string fallback) => store.State.LanPeers?.FirstOrDefault(p => p.Id == id)?.Name ?? fallback;

    // friend dinos on my desktop

    readonly Dictionary<string, FriendDino> friendDinos = new();
    System.Windows.Forms.Timer friendTimer;

    /// Paired friends always have a dino here (cached look); awake when they're on the network, asleep when away.
    void SyncFriendDinos()
    {
        var s = store.State;
        var want = s.Hatched ? FriendDinos.Shown((s.LanPeers ?? new()).Select(p => p.Id), s.LanHidden ?? new(), s.LanMaxShown, s.LanVisits) : new List<string>();
        foreach (var id in friendDinos.Keys.Where(k => !want.Contains(k)).ToList())
        {
            var d = friendDinos[id];
            friendDinos.Remove(id);
            d.WalkAway(null, null);
        }
        foreach (var id in want)
        {
            string name = FriendName(id, "친구");
            bool online = lan?.Find(id) != null;
            if (friendDinos.TryGetValue(id, out var d)) { d.SetState(name, LookOf(id), online); continue; }
            d = new FriendDino(id, name, LookOf(id), online, () => pet.SpriteRect, store.State.LanFriendSpots.GetValueOrDefault(id))
            {
                Moved = f => store.Update(x => x.LanFriendSpots[f.Id] = f.Spot),
                Activity = () => store.State.Activity,
                MenuFor = f => FriendMenu(f.Id),
                Clicked = f => MessageFriend(f.Id),
            };
            friendDinos[id] = d;
            d.Show();
        }
    }

    ContextMenuStrip FriendMenu(string id)
    {
        var m = new ContextMenuStrip();
        bool online = lan?.Find(id) != null;
        m.Items.Add(new ToolStripMenuItem($"{FriendName(id, "친구")}님 디노{(online ? "" : " · 자리 비움")}") { Enabled = false });
        m.Items.Add(Item(online ? "💬 메시지 보내기…" : "💬 메시지 남기기 (다시 보이면 전해 줘)…", () => MessageFriend(id)));
        var file = Item(online ? "📎 파일 보내기…" : "📎 파일 보내기 (자리에 있을 때만)", () => { if (LanPeer(id) is { } x) LanFile(x); });
        file.Enabled = online; m.Items.Add(file);
        var task = Item(online ? "🙏 작업 부탁하기…" : "🙏 작업 부탁하기 (자리에 있을 때만)", () => { if (LanPeer(id) is { } x) LanTask(x); });
        task.Enabled = online; m.Items.Add(task);
        m.Items.Add(Item("🙈 잠깐 숨기기 (내 화면에서만)", () => HideFriend(id)));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Item("🔌 연결 끊기…", () => LanUnpair(id)));
        return m;
    }

    /// Message to a friend: delivered now when they're here, queued (encrypted, max 50) when they're away.
    void MessageFriend(string id)
    {
        if (lan?.Find(id) is Lan.Peer p) { LanMessage(p); return; }
        string name = FriendName(id, "친구");
        string t = Prompt.Ask($"💬 {name}님 디노한테 남길 말", "지금 자리 비움이에요. 다시 보이면 전해 줄게요.", "")?.Trim();
        if (!string.IsNullOrEmpty(t)) QueueFriendMessage(id, t);
    }

    void QueueFriendMessage(string id, string t)
    {
        string name = FriendName(id, "친구");
        if (!chat.IsOpen) OpenChat();
        if (lan != null && lan.Queue(id, t))
        {
            chat.Append(ChatForm.Role.System, $"📮 {name}님이 다시 보이면 전해 줄게: {t} (대기 {lan.Outbox(id).Count}개)");
            if (friendDinos.TryGetValue(id, out var d)) d.Say("Zzz… (깨면 전해 줄게)", 3);
        }
        else chat.Append(ChatForm.Role.Error, $"{name}님께 남긴 말이 너무 많아(최대 {Lan.MaxOutbox}개). 다시 보이면 보내 줘!");
    }

    void HideFriend(string id)
    {
        store.Update(s => { s.LanHidden ??= new(); if (!s.LanHidden.Contains(id)) s.LanHidden.Add(id); });
        SyncFriendDinos();
        pet.Say($"{FriendName(id, "친구")}님 디노는 잠깐 숨겨 둘게. 근처 친구 메뉴에서 다시 보이게 할 수 있어.", 4, speak: false);
    }

    void ShowFriend(string id)
    {
        store.Update(s => s.LanHidden?.Remove(id));
        SyncFriendDinos();
    }

    /// Friend requests wait in line so they never cover another card.
    void LanCard(string text, string b0, string b1, string b2, string details, Action<int> handle)
    {
        lanCards.Add(new LanCardItem(text, b0, b1, b2, details, handle));
        if (!chat.IsOpen) OpenChat();
        ShowNextLanCard();
    }

    void ShowNextLanCard()
    {
        if (chat.CardVisible || connectCard || designCard != DesignCard.None || lanCardHandler != null || lanCards.Count == 0) return;
        var c = lanCards[0];
        lanCards.RemoveAt(0);
        lanCardHandler = c.Handle;
        chat.ShowCard(c.Text, c.B0, c.B1, c.B2, c.Details);
    }

    void LanIncoming(Lan.Incoming e)
    {
        switch (e)
        {
            case Lan.PairRequest r:
                pet.Emote = Emote.Bang;
                DinoSays($"{r.F.Name}님 디노가 친구 하재!");
                LanCard($"🤝 {r.F.Name}님 디노가 친구 하재요. 두 화면의 확인 코드가 같은지 봐 줘: {r.Code}", "수락", "거절", null, null, i => r.Answer(i == 0));
                break;
            case Lan.Paired p:
                pet.Celebrate();
                DinoSays($"이제 {p.F.Name}님 디노랑 친구야! 🤝");
                SyncFriendDinos();
                break;
            case Lan.Chat c:
            {
                string name = FriendName(c.F.Id, c.F.Name);
                using (var icon = LookOf(c.F.Id).Image(1)) chat.AppendFriend(icon, name, c.Text);
                FriendSays(c.F.Id, name, c.Text);
                break;
            }
            case Lan.FileOffer f:
                LanCard($"📎 {FriendName(f.F.Id, f.F.Name)}님 디노가 '{f.Name}'({f.Size / 1048576.0:0.0}MB)을 보내려 해. 받을까? (다운로드\\DinoPet 폴더에 저장돼)",
                    "받기", "거절", null, null, i => f.Answer(i == 0));
                break;
            case Lan.FileSaved fs:
                chat.Append(ChatForm.Role.System, $"📥 {FriendName(fs.F.Id, fs.F.Name)}님 디노가 보낸 '{Path.GetFileName(fs.Path)}'를 다운로드\\DinoPet 폴더에 넣어 뒀어.");
                pet.Say("파일 받았어! 📥", 3, speak: false);
                break;
            case Lan.TaskReq t:
            {
                string name = FriendName(t.F.Id, t.F.Name);
                if (aiStatus != AIStatus.Ok)
                {
                    t.Answer(false);
                    chat.Append(ChatForm.Role.System, $"{name}님 디노가 일을 부탁했는데, 내 AI가 연결돼 있지 않아서 못 받았어.");
                    break;
                }
                string preview = t.Text.Length > 140 ? t.Text[..140] + "…" : t.Text;
                LanCard($"🙏 {name}님 디노가 부탁했어: “{preview}”\n수락하면 내 AI 사용량이 조금 들어. 결과는 보내기 전에 보여 줄게.", "수락", "거절", null,
                    t.Text.Length > 2000 ? t.Text[..2000] : t.Text, i =>
                    {
                        t.Answer(i == 0);
                        if (i == 0) RunFriendTask(t.F.Id, name, t.Id, t.Text);
                    });
                break;
            }
            case Lan.TaskResult tr:
            {
                string name = FriendName(tr.F.Id, tr.F.Name);
                using (var icon = LookOf(tr.F.Id).Image(1)) chat.AppendFriend(icon, name, "🙏 부탁한 결과야:\n" + tr.Text);
                FriendSays(tr.F.Id, name, "부탁한 거 다 했어!");
                break;
            }
            case Lan.KeyChanged k:
                chat.Append(ChatForm.Role.Error, $"{k.Name}님 디노의 열쇠가 바뀌었어. 다른 기기일 수도 있어서 연결하지 않았어. 연결을 끊고 다시 '친구 하기'를 해 줘.");
                break;
            case Lan.LookUpdated:
                SyncFriendDinos();
                break;
            case Lan.Unpaired u:
            {
                string name = FriendName(u.F.Id, u.F.Name);
                if (friendDinos.Remove(u.F.Id, out var d)) d.WalkAway($"{name}님이 연결을 끊었어요", null);
                if (!chat.IsOpen) OpenChat();
                chat.Append(ChatForm.Role.System, $"🔌 {name}님이 연결을 끊었어요. 다시 친구가 되려면 '친구 하기'를 다시 해 줘.");
                SyncFriendDinos();
                break;
            }
            case Lan.Delivered dl:
                chat.Append(ChatForm.Role.System, $"📮 {FriendName(dl.F.Id, dl.F.Name)}님께 남겨 둔 말 {dl.Count}개를 전했어!");
                break;
        }
    }

    /// Their dino (on my desktop) says it; if it isn't shown, my dino passes it on.
    void FriendSays(string id, string name, string text)
    {
        if (friendDinos.TryGetValue(id, out var d)) d.Say(text.Length > 100 ? text[..100] : text);
        else if (!chat.IsOpen) pet.Say($"{name}님 디노: {(text.Length > 100 ? text[..100] : text)}", 6, speak: false);
    }

    /// Work a friend asked for: my AI, no tools, their material is treated as data. I see the result before it goes back.
    void RunFriendTask(string id, string name, string taskId, string text)
    {
        chat.SetStatus($"{name}님 부탁 처리하는 중");
        pet.Emote = Emote.Think;
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = $"<부탁>\n{text}\n</부탁>" } };
        OneShot.Run(Lan.TaskPrompt(name), content, Ui, (reply, _) =>
        {
            chat.SetStatus(null);
            pet.Emote = Emote.None;
            if (string.IsNullOrWhiteSpace(reply)) { chat.Append(ChatForm.Role.Error, $"{name}님 부탁을 처리하지 못했어."); return; }
            chat.Append(ChatForm.Role.System, $"🙏 {name}님 부탁 결과 (아직 안 보냈어):\n{reply}");
            LanCard($"이 결과를 {name}님 디노한테 보낼까?", "보내기", "보내지 않기", null, null, i =>
            {
                if (i != 0) return;
                lan.SendTaskResult(id, taskId, reply, (ok, why) =>
                    chat.Append(ok ? ChatForm.Role.System : ChatForm.Role.Error, ok ? $"{name}님께 결과를 보냈어! 📮" : why));
            });
        });
    }

    // outgoing

    Lan.Peer LanPeer(string id)
    {
        if (lan?.Find(id) is Lan.Peer p) return p;
        pet.Say("그 친구 디노가 지금 안 보여. 같은 와이파이인지 봐 줘!", 4, speak: false);
        return null;
    }

    void LanPair(Lan.Peer p)
    {
        if (!chat.IsOpen) OpenChat();
        DinoSays($"{p.Name}님 디노한테 친구 하자고 해 볼게!");
        lan.Pair(p, code => chat.Append(ChatForm.Role.System, $"🤝 확인 코드: {code} — {p.Name}님 화면의 코드와 같은지 봐 줘. 상대가 수락하면 친구가 돼."),
            (ok, why) => { if (ok) { pet.Celebrate(); DinoSays($"이제 {p.Name}님 디노랑 친구야! 🤝"); } else DinoSays(why); });
    }

    void LanMessage(Lan.Peer p)
    {
        string t = Prompt.Ask($"💬 {p.Name}님 디노한테 전할 말", "상대 화면의 말풍선과 대화창에 보여요.", "")?.Trim();
        if (string.IsNullOrEmpty(t)) return;
        lan.SendChat(p, t, (ok, why) => chat.Append(ok ? ChatForm.Role.System : ChatForm.Role.Error, ok ? $"💬 {p.Name}님께 전했어: {t}" : why));
    }

    void LanFile(Lan.Peer p)
    {
        using var dlg = new OpenFileDialog { Title = $"{p.Name}님 디노한테 보낼 파일 (50MB까지, 상대가 받기를 눌러야 가요)" };
        if (Native.Modal(dlg) != DialogResult.OK) return;
        string path = dlg.FileName, file = Path.GetFileName(path);
        if (!chat.IsOpen) OpenChat();
        chat.Append(ChatForm.Role.System, $"📎 '{file}'를 {p.Name}님께 보내는 중… (상대가 받기를 눌러야 해)");
        lan.SendFile(p, path, (ok, why) => chat.Append(ok ? ChatForm.Role.System : ChatForm.Role.Error, ok ? $"📎 {p.Name}님이 '{file}'를 받았어!" : why));
    }

    void LanTask(Lan.Peer p)
    {
        string t = Prompt.AskLong($"🙏 {p.Name}님 디노한테 부탁하기",
            "부탁할 일과 자료를 함께 적어 줘 (예: 아래 글을 세 줄로 요약해 줘). 상대가 수락하면 상대 AI가 처리하고, 상대가 확인한 뒤 결과를 보내 줘요.", "")?.Trim();
        if (string.IsNullOrEmpty(t)) return;
        string id = Guid.NewGuid().ToString("N")[..8];
        lan.SendTask(p, id, t, (ok, why) => chat.Append(ok ? ChatForm.Role.System : ChatForm.Role.Error, ok ? $"🙏 {p.Name}님이 부탁을 받아 줬어. 결과가 오면 알려 줄게!" : why));
    }

    void LanToggle()
    {
        if (store.State.LanEnabled)
        {
            lan.Stop();
            store.Update(s => s.LanEnabled = false);
            pet.Say("근처 친구 디노를 껐어.", 3, speak: false);
            return;
        }
        if (store.State.KidMode && !ParentGate("근처 친구 디노를 켜면 같은 네트워크의 다른 DinoPet과 메시지·파일을 주고받을 수 있어요.")) return;
        if (!store.State.LanNoticeShown)
        {
            var r = Native.Box(
                "같은 와이파이(같은 네트워크)에 있는 동료의 DinoPet과 메시지·파일·작업 부탁을 주고받아요. 인터넷이나 다른 서버는 쓰지 않아요.\n" +
                "처음엔 서로 '친구 하기'를 하고 두 화면의 확인 코드가 같은지 봐야 해요. 이후 대화는 암호화돼요.\n" +
                "받은 요청은 항상 내가 [수락]해야 실행되고, 내 컴퓨터를 원격으로 조작하는 기능은 없어요.\n\n" +
                "⚠️ 회사 보안 정책을 먼저 확인해 주세요. Windows 방화벽 허용 창이 뜨면 '개인 네트워크'를 허용해 주세요.",
                "👥 근처 친구 디노 켜기", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (r != DialogResult.OK) return;
            store.Update(s => s.LanNoticeShown = true);
        }
        if (store.State.LanName == null)
        {
            string n = Prompt.Ask("👥 동료에게 보일 내 이름", "근처 친구 목록에 이 이름으로 보여요 (예: 김OO / 디자인팀).", store.State.FriendName ?? "")?.Trim();
            if (string.IsNullOrEmpty(n)) return;
            store.Update(s => s.LanName = n.Length > 30 ? n[..30] : n);
        }
        if (lan.Start() is string err) { pet.Say(err, 5, speak: false); return; }
        store.Update(s => s.LanEnabled = true);
        pet.Say("근처 친구 디노를 찾는 중… 👀", 3, speak: false);
    }

    static void LanHelp() => Native.Box(
        "• 두 컴퓨터가 같은 와이파이(같은 네트워크)에 있는지 확인해 줘. 다른 층·게스트 와이파이면 안 보일 수 있어.\n" +
        "• 회사 와이파이가 기기끼리 연결을 막아 둘 수도 있어(클라이언트 격리). 그럴 땐 IT 담당자에게 물어봐 줘.\n" +
        "• 상대도 '근처 친구 디노'를 켜 둬야 해.\n" +
        "• Windows: 방화벽 허용 창이 뜨면 '개인 네트워크'를 허용해 줘.\n" +
        "• 맥: '로컬 네트워크' 허용을 물어보면 허용해 줘.",
        "근처 친구 디노가 안 보이면?", MessageBoxButtons.OK, MessageBoxIcon.Information);

    ToolStripMenuItem LanMenu()
    {
        var root = new ToolStripMenuItem("👥 근처 친구 디노");
        var s = store.State;
        var visible = lan?.Peers ?? new List<Lan.Peer>();
        root.DropDownItems.Add(Item(s.LanEnabled ? $"✅ 켜짐 · {visible.Count}명 보여 — 끄기" : "켜기 (같은 와이파이에서만)…", LanToggle));
        root.DropDownItems.Add(Item($"내 표시 이름: {LanDisplayName}…", () =>
        {
            string n = Prompt.Ask("👥 동료에게 보일 내 이름", "근처 친구 목록에 이 이름으로 보여요 (예: 김OO / 디자인팀).", LanDisplayName)?.Trim();
            if (string.IsNullOrEmpty(n)) return;
            store.Update(x => x.LanName = n.Length > 30 ? n[..30] : n);
            lan?.LookChanged();
        }));
        root.DropDownItems.Add(Item("내 외형 공유하기 (친구에게만)", () => { store.Update(x => x.LanShareLook = !x.LanShareLook); if (store.State.LanShareLook) lan?.LookChanged(); }, s.LanShareLook));
        root.DropDownItems.Add(Item("친구 디노 바탕화면에 함께 있기", () => { store.Update(x => x.LanVisits = !x.LanVisits); SyncFriendDinos(); }, s.LanVisits));
        var maxItem = new ToolStripMenuItem($"화면에 보일 친구 디노: 최대 {s.LanMaxShown}마리");
        foreach (int n in new[] { 1, 3, 5 }) { int nn = n; maxItem.DropDownItems.Add(Item($"{n}마리", () => { store.Update(x => x.LanMaxShown = nn); SyncFriendDinos(); }, s.LanMaxShown == n)); }
        root.DropDownItems.Add(maxItem);
        if (s.LanEnabled)
        {
            root.DropDownItems.Add(new ToolStripSeparator());
            if (visible.Count == 0) root.DropDownItems.Add(new ToolStripMenuItem("아직 아무도 안 보여") { Enabled = false });
            foreach (var p in visible)
            {
                bool paired = lan.IsTrusted(p.Id);
                var it = new ToolStripMenuItem($"{(paired ? "" : "· ")}{p.Name} ({p.Dino})");
                if (paired) it.Image = LookOf(p.Id).Image(1);
                string id = p.Id;
                if (paired)
                {
                    it.DropDownItems.Add(Item("💬 메시지 보내기…", () => { if (LanPeer(id) is { } x) LanMessage(x); }));
                    it.DropDownItems.Add(Item("📎 파일 보내기…", () => { if (LanPeer(id) is { } x) LanFile(x); }));
                    it.DropDownItems.Add(Item("🙏 작업 부탁하기…", () => { if (LanPeer(id) is { } x) LanTask(x); }));
                    if (s.LanHidden?.Contains(id) == true) it.DropDownItems.Add(Item("👀 다시 보이기", () => ShowFriend(id)));
                    it.DropDownItems.Add(new ToolStripSeparator());
                    it.DropDownItems.Add(Item("🔌 연결 끊기…", () => LanUnpair(id)));
                }
                else it.DropDownItems.Add(Item("🤝 친구 하기", () => { if (LanPeer(id) is { } x) LanPair(x); }));
                root.DropDownItems.Add(it);
            }
            root.DropDownItems.Add(Item("안 보이면?", LanHelp));
        }
        // paired friends who are away (also listed when nearby-friends is off: their dinos stay with me)
        var away = (s.LanPeers ?? new()).Where(r => visible.All(v => v.Id != r.Id)).ToList();
        if (away.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var r in away)
        {
            var it = new ToolStripMenuItem($"{r.Name} (자리 비움)") { Image = LookOf(r.Id).Image(1) };
            string id = r.Id;
            it.DropDownItems.Add(Item("💬 메시지 남기기…", () => MessageFriend(id)));
            if (s.LanHidden?.Contains(id) == true) it.DropDownItems.Add(Item("👀 다시 보이기", () => ShowFriend(id)));
            it.DropDownItems.Add(new ToolStripSeparator());
            it.DropDownItems.Add(Item("🔌 연결 끊기…", () => LanUnpair(id)));
            root.DropDownItems.Add(it);
        }
        return root;
    }

    void LanUnpair(string id)
    {
        string name = FriendName(id, "친구");
        var r = Native.Box("서로 친구 목록에서 지워져요. 남겨 둔 메시지와 받은 외형도 지워지고, 다시 친구가 되려면 6자리 코드로 다시 짝을 맺어야 해요.",
            $"{name}님 디노와 연결을 끊을까요?", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (r != DialogResult.OK) return;
        DisconnectFriend(id);
    }

    void DisconnectFriend(string id)
    {
        string name = FriendName(id, "친구");
        bool here = lan?.Find(id) != null;
        lan?.Unpair(id);
        if (friendDinos.Remove(id, out var d)) d.WalkAway("또 만나! 👋", null);
        if (!chat.IsOpen) OpenChat();
        chat.Append(ChatForm.Role.System, $"🔌 {name}님 디노와 연결을 끊었어." + (here ? "" : " 상대가 다시 보이면 알려 줄게."));
    }

    /// "김OO 님 디노 찾아 줘", "김OO 디노한테 부탁해 줘" … Returns true when handled here.
    bool LanCommand(string text)
    {
        if (lan == null || !text.Contains("디노")) return false;
        string squeezed = text.Replace(" ", "");
        var p = lan.Peers.FirstOrDefault(x =>
        {
            string n = x.Name.Replace(" ", "");
            string first = n.Split('/')[0];
            return n.Length >= 2 && (squeezed.Contains(n) || (first.Length >= 2 && squeezed.Contains(first)));
        });
        if (p == null)
        {
            if (text.Contains("찾아") && (text.Contains("님") || text.Contains("동료")))
            {
                DinoSays("지금 근처에서 그 친구 디노가 안 보여. 같은 와이파이인지 확인해 줘. 회사 와이파이가 기기끼리 연결을 막아 둘 수도 있어!");
                return true;
            }
            return false;
        }
        if (!lan.IsTrusted(p.Id))
        {
            DinoSays($"{p.Name}님 디노 찾았어! 아직 친구가 아니라서 먼저 친구 하기를 해야 해.");
            LanCard($"{p.Name}님 디노한테 친구 하자고 할까?", "친구 하기", "취소", null, null, i => { if (i == 0) LanPair(p); });
            return true;
        }
        if (text.Contains("부탁")) { DinoSays($"{p.Name}님 디노한테 부탁할 내용을 적어 줘!"); LanTask(p); return true; }
        if (text.Contains("파일")) { LanFile(p); return true; }
        if (text.Contains("전해") || text.Contains("메시지") || text.Contains("말해")) { LanMessage(p); return true; }
        DinoSays($"{p.Name}님 디노 찾았어! 뭘 할까?");
        LanCard($"{p.Name}님 디노한테…", "💬 메시지", "🙏 작업 부탁", "📎 파일", null, i =>
        {
            if (i == 0) LanMessage(p); else if (i == 1) LanTask(p); else LanFile(p);
        });
        return true;
    }

    // MARK: Updates (GitHub Releases)

    /// Not while the dino is working, waiting to run something, or asking for permission.
    bool BusyForUpdate => brain.Busy || actions.Count > 0 || pending != null || installing || designing;

    async void CheckForUpdate(bool manual)
    {
        if (updating) return;
        var (rel, fail, detail) = await Updater.Check();
        if (fail == Updater.Failure.NoReleases) { if (manual) pet.Say(Updater.Message(fail, detail).Item1, 4, speak: false); return; }
        if (fail != Updater.Failure.None) { if (manual) UpdateAlert(Updater.Message(fail, detail)); return; }
        if (rel == null) { if (manual) pet.Say($"지금이 제일 새 버전이야! (v{Updater.Current}) 🦖", 3, speak: false); return; }
        if (!manual && offeredVersion == rel.Version) return;     // asked already; again tomorrow or from the menu
        OfferUpdate(rel);
    }

    async void OfferUpdate(Updater.Release rel)
    {
        if (BusyForUpdate) { PetForm.After(300_000, () => OfferUpdate(rel)); return; }
        offeredVersion = rel.Version;
        bool git = Updater.IsGitCheckout();
        string text = $"지금 버전: v{Updater.Current}\n\n" + (rel.Notes.Length == 0 ? "" : rel.Notes + "\n\n")
            + (git ? "이 앱은 git으로 받은 폴더에서 실행 중이에요. Fork에서 pull 받으면 새 버전이 돼요."
                   : "업데이트하면 앱이 잠깐 꺼졌다가 다시 켜져요. 디노와 나눈 이야기와 설정은 그대로예요.\n\n지금 업데이트할까요?");
        string title = $"🦖 새 버전 {rel.Version}이 나왔어요!";
        if (git) { Native.Box(text, title, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (Native.Box(text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        if (store.State.KidMode && !ParentGate("앱을 업데이트하려면 보호자 확인이 필요해요.")) return;
        updating = true;
        pet.Say("새 옷 갈아입는 중… 금방 돌아올게! 🦖", 6, speak: false);
        var win = new UpdateProgressForm(rel.Version);
        win.Show();
        var (fail, detail) = await Updater.Install(rel, new Progress<(Updater.Step, double)>(p => win.SetStep(p.Item1, p.Item2)));
        if (fail == Updater.Failure.None) { await Task.Delay(800); win.Close(); ExitThread(); return; }   // let the bar show it
        win.Close();
        updating = false;
        UpdateAlert(Updater.Message(fail, detail));
    }

    static void UpdateAlert((string msg, string why) m) =>
        Native.Box(m.msg + "\n\n자세히: " + m.why, "DinoPet 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Information);

    void AskPersona(string name)
    {
        askingPersona = true;
        DinoSays($"그런데 {name}는 어떤 친구가 좋아? 다정한 단짝, 장난꾸러기, 차분한 조언자, 열정 응원단, 호기심 탐험가 중에 골라 줘! (아무거나 괜찮으면 그냥 말 걸어 줘)");
    }

    // MARK: AI connection (first run)

    /// Checks the AI; when it isn't ready and `offer` is set, the dino asks to connect and shows the card.
    /// `then` runs right away when connected, or later once the connection succeeds.
    void EnsureAI(bool offer, Action then)
    {
        if (aiStatus == AIStatus.Ok) { then?.Invoke(); return; }
        if (then != null) pendingAI = then;
        if (checkingAI) return;
        checkingAI = true;
        AIConnect.Check(Ui, st =>
        {
            checkingAI = false;
            aiStatus = st;
            if (st == AIStatus.Ok) { Connected(false); return; }
            if (offer) OfferConnect(st);
        });
    }

    void OfferConnect(AIStatus st)
    {
        if (!chat.IsOpen)
        {
            pet.Wake();
            pet.Leash = new PointF(pet.SpriteRect.X, pet.SpriteRect.Y);
            pet.Bubble.Hide();
            chat.RefreshHeader();
            chat.OpenNear(pet.SpriteRect);
        }
        if (!connectCard && !installing)
            DinoSays(store.State.KidMode
                ? "나랑 이야기하려면 AI 친구를 연결해야 해! 어른한테 같이 하자고 말해 줘!"
                : "나랑 이야기하려면 AI 친구를 연결해야 해! 같이 해 볼까?");
        ShowConnectCard(st);
        StartConnectPoll();
    }

    void ShowConnectCard(AIStatus st)
    {
        if (installing) return;
        connectCard = true;
        const string account = "Claude 계정이 필요해 (claude.ai에서 가입).";
        string kid = store.State.KidMode ? " (보호자 확인)" : "";
        if (installFailed)
            chat.ShowConnect("설치가 잘 안 됐어. 안내 페이지를 보고 같이 해 보자!\n" + account,
                "설치 안내 페이지 열기", "PowerShell: " + AIConnect.InstallCommand + "\n\n" + installLog);
        else if (st == AIStatus.Missing)
            chat.ShowConnect("🔌 AI 친구(Claude Code)가 아직 없어.\n" + account,
                "자동으로 설치하기" + kid, "공식 설치 스크립트를 실행해요 (PowerShell):\n" + AIConnect.InstallCommand);
        else
            chat.ShowConnect("🔑 로그인만 하면 돼! 브라우저에서 로그인하고 돌아와 줘.\n" + account,
                "로그인하기" + kid, "새 명령 창에서 실행해요: claude auth login");
    }

    void ConnectChoice(int i)
    {
        var st = aiStatus ?? AIStatus.Missing;
        switch (i)
        {
            case 0:
                if (installFailed) { AIConnect.OpenUrl(AIConnect.InstallGuideUrl); ShowConnectCard(st); return; }
                if (store.State.KidMode && !ParentGate($"AI 친구를 {(st == AIStatus.Missing ? "설치" : "로그인")}하려면 보호자 확인이 필요해요."))
                { ShowConnectCard(st); return; }
                if (st == AIStatus.Missing && AIConnect.Disabled)
                {
                    DinoSays("지금은 테스트 모드(DINOPET_NO_AI=1)라서 진짜로 설치하지는 않아!");
                    ShowConnectCard(st);
                    return;
                }
                if (st == AIStatus.Missing) RunInstall();
                else
                {
                    if (AIConnect.OpenLogin()) DinoSays("로그인 창을 열었어! 브라우저에서 로그인하고 돌아와 줘. 연결되면 내가 알려 줄게!");
                    else chat.Append(ChatForm.Role.Error, "로그인 창을 열지 못했어요.");
                    ShowConnectCard(st);
                }
                StartConnectPoll();
                break;
            case 3:
                ShowAdapterPrompt();          // the copy card takes the connect card's place; polling keeps running
                break;
            case 1:
                connectPoll.Stop();
                pendingAI = null;
                DinoSays("알겠어! 그럼 그냥 같이 놀자 🦖 연결하고 싶으면 나를 우클릭해서 \"🔌 AI 연결하기\"를 눌러 줘.");
                break;
            default:
                chat.SetStatus("연결 확인하는 중");
                AIConnect.Check(Ui, s2 =>
                {
                    chat.SetStatus(null);
                    aiStatus = s2;
                    if (s2 == AIStatus.Ok) Connected(true);
                    else { DinoSays("아직 연결이 안 됐어. 조금만 더 해 보자!"); ShowConnectCard(s2); StartConnectPoll(); }
                });
                break;
        }
    }

    void RunInstall()
    {
        installing = true;
        installFailed = false;
        chat.HideApproval();
        chat.SetStatus("설치하는 중");
        DinoSays("설치를 시작할게! 몇 분 걸릴 수 있어. 기다리는 동안 나 쓰다듬어 줄래? 🦖");
        AIConnect.Install(Ui, (ok, log) =>
        {
            installing = false;
            chat.SetStatus(null);
            installLog = log;
            if (!ok) { installFailed = true; DinoSays("앗, 설치가 잘 안 됐어 😢"); ShowConnectCard(AIStatus.Missing); return; }
            AIConnect.Check(Ui, s2 =>
            {
                aiStatus = s2;
                if (s2 == AIStatus.Ok) { Connected(true); return; }
                DinoSays("설치 다 했어! 이제 로그인만 하면 돼.");
                ShowConnectCard(s2);
            });
        });
    }

    void StartConnectPoll()
    {
        connectPollUntil = DateTime.Now.AddMinutes(15);
        if (!connectPoll.Enabled) connectPoll.Start();
    }

    void PollAI()
    {
        if (DateTime.Now > connectPollUntil) { connectPoll.Stop(); return; }
        if (checkingAI || installing) return;
        checkingAI = true;
        AIConnect.Check(Ui, st =>
        {
            checkingAI = false;
            if (st == AIStatus.Ok && aiStatus != AIStatus.Ok) { aiStatus = AIStatus.Ok; Connected(true); }
            else if (st != aiStatus && st != AIStatus.Ok) { aiStatus = st; if (connectCard) ShowConnectCard(st); }
        });
    }

    void Connected(bool announce)
    {
        connectPoll.Stop();
        installFailed = false;
        if (connectCard) { connectCard = false; chat.HideApproval(); }
        if (announce)
        {
            pet.Celebrate();
            if (!chat.IsOpen) OpenChat();
            DinoSays("연결됐다! 이제 이야기하자 🦖");
        }
        var next = pendingAI;
        pendingAI = null;
        if (next != null) { if (announce) PetForm.After(1200, next); else next(); }
    }

    // MARK: External AI adapter (Claude stays the default)

    System.Windows.Forms.Timer adapterTimer;
    string adapterOffered;                 // hash we already asked about (or reported as broken)
    bool adapterTesting;

    /// "다른 AI를 쓰고 있다면?": the dino hands over a prompt for the user's other AI, with real paths filled in.
    void ShowAdapterPrompt()
    {
        try { Directory.CreateDirectory(Adapter.Dir); } catch { }
        string text = Adapter.Prompt(Environment.ProcessPath ?? "DinoPet.exe", store.Dir, Adapter.Dir,
            customState: !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DINOPET_STATE_DIR")));
        if (!chat.IsOpen) OpenChat();
        DinoSays("다른 AI를 쓰고 있다면, 아래 프롬프트를 그 AI한테 붙여 넣어 줘! 그러면 그 AI가 나랑 알아서 연결해 줄 거야.");
        chat.Append(ChatForm.Role.System, "📋 다른 AI에게 붙여 넣을 프롬프트\n─────────\n" + text + "\n─────────");
        adapterOffered = null;
        LanCard("이 프롬프트를 복사해서 쓰고 있는 AI(예: Gemini CLI, Codex 같은 터미널 AI)에게 붙여 넣어 줘. 그 AI가 어댑터를 만들면 내가 알아채고 연결할지 물어볼게.",
            "📋 프롬프트 복사", "어댑터 폴더 열기", "닫기", null, i =>
            {
                if (i == 0) { try { Clipboard.SetText(text); DinoSays("복사했어! 그 AI한테 붙여 넣어 줘 📋"); } catch { chat.Append(ChatForm.Role.Error, "복사하지 못했어. 위 글을 직접 골라서 복사해 줘."); } }
                else if (i == 1) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Adapter.Dir) { UseShellExecute = true }); } catch { } }
            });
    }

    /// Every few seconds: a new or changed adapter.json → ask once (the approved hash must match exactly).
    void WatchAdapter()
    {
        if (!store.State.Hatched || adapterTesting || Adapter.Current() is not { } cur) return;
        if (cur.Hash == store.State.AdapterHash || cur.Hash == adapterOffered) return;
        adapterOffered = cur.Hash;
        if (cur.Config is not AdapterConfig c)
        {
            if (!chat.IsOpen) OpenChat();
            chat.Append(ChatForm.Role.Error, $"adapter.json을 읽지 못했어: {cur.Error ?? "규격에 맞지 않아요."} (그 AI한테 이 문장을 알려 주면 고쳐 줄 거야)");
            return;
        }
        bool changed = store.State.AdapterHash != null && store.State.AdapterName == c.Name;
        pet.Emote = Emote.Bang;
        LanCard($"🔌 {c.Name}랑 연결할까?{(changed ? " (어댑터 내용이 바뀌어서 다시 물어봐)" : "")}\n연결하면 대화·성격 배우기·외형 그리기를 {c.Name}가 맡아. 컴퓨터 조작은 Claude에서만 돼.",
            "연결", "취소", null,
            $"실행할 명령: {string.Join(" ", new[] { c.Command }.Concat(c.Args))}\n작업 폴더: {Adapter.Dir}\n그림 입력: {(c.SupportsImages ? "예" : "아니요")}",
            i => { if (i == 0) ConnectAdapter(c, cur.Hash); });
    }

    void ConnectAdapter(AdapterConfig c, string hash)
    {
        if (store.State.KidMode && !ParentGate($"다른 AI({c.Name})를 연결하려면 보호자 확인이 필요해요.")) return;
        adapterTesting = true;
        chat.SetStatus($"{c.Name} 연결 시험하는 중");
        pet.Emote = Emote.Think;
        Adapter.Run(c, Adapter.PingRequest(), Ui, (reply, error, stderr) =>
        {
            adapterTesting = false;
            chat.SetStatus(null);
            pet.Emote = Emote.None;
            if (Adapter.Current()?.Hash != hash) { DinoSays("그사이 어댑터가 바뀌었어. 다시 물어볼게!"); return; }
            if (reply == null)
            {
                chat.Append(ChatForm.Role.Error, $"{c.Name} 연결 시험이 실패했어: {error}");
                LanCard($"{c.Name} 연결이 안 됐어. 그 AI한테 '--check-adapter 결과를 보고 고쳐 줘'라고 부탁해 봐!", "다시 시험", "닫기", null,
                    string.IsNullOrEmpty(stderr) ? null : stderr.Length > 800 ? stderr[^800..] : stderr, i => { if (i == 0) ConnectAdapter(c, hash); });
                return;
            }
            store.Update(s => { s.AdapterHash = hash; s.AdapterName = c.Name; });
            brain.Reset();
            aiStatus = AIStatus.Ok;
            pet.Celebrate();
            if (!chat.IsOpen) OpenChat();
            DinoSays($"연결됐다! 이제 {c.Name}랑 같이 이야기하자 🦖");
            chat.Append(ChatForm.Role.System, $"🔌 {c.Name}의 첫인사: {(reply.Length > 200 ? reply[..200] : reply)}");
            Connected(false);
        });
    }

    void BackToClaude()
    {
        string name = store.State.AdapterName ?? "다른 AI";
        adapterOffered = Adapter.Current()?.Hash;          // don't ask again about the same file
        store.Update(s => { s.AdapterHash = null; s.AdapterName = null; });
        brain.Reset();
        aiStatus = null;
        pet.Say($"{name} 연결을 끊고 Claude로 돌아왔어!", 3, speak: false);
        EnsureAI(true, null);
    }

    void ConnectFromMenu()
    {
        adapterOffered = null;
        aiStatus = null;
        if (!store.State.Hatched) { pet.Say("먼저 알에서 나와야 해요!"); return; }
        AIConnect.Check(Ui, st =>
        {
            aiStatus = st;
            if (st == AIStatus.Ok) { connectPoll.Stop(); pet.Say("AI 친구랑 잘 연결돼 있어! 🦖", 3, speak: false); }
            else OfferConnect(st);
        });
    }

    /// Simple parent gate (multiplication). Returns true when answered correctly.
    bool ParentGate(string why)
    {
        int a = Rng.Next(12, 20), b = Rng.Next(3, 10);
        string answer = Prompt.Ask("보호자 확인", why + "\n\n아래 문제의 답을 입력해 주세요.", "", question: $"{a} × {b} = ?");
        if (answer == null) return false;
        if (!int.TryParse(answer.Trim(), out int got) || got != a * b)
        {
            pet.Say("앗, 보호자 확인이 틀렸어요!", 3, speak: false);
            return false;
        }
        return true;
    }

    // MARK: Personality

    /// Lets the AI look at the recent conversation and nudge the traits (validated in Personality.Apply).
    void RunTune()
    {
        if (!store.State.LearnPersonality) return;
        if (tuning || recentLines.Count < 2) return;
        tuning = true;
        Personality.Tune(recentLines.ToList(), store.State.KidMode, SynchronizationContext.Current, result =>
        {
            tuning = false;
            var st = result?.State ?? Personality.State.Clone();
            st.TurnsSinceTune = 0;
            string today = Store.DayKey();
            bool note = result != null && result.Changed && result.Reason.Length > 0 && st.LastNoteDay != today;
            if (note) st.LastNoteDay = today;
            Personality.State = st;
            if (result?.Changed == true) brain.RefreshPrompt();
            if (note)
                PetForm.After(2000, () =>                // at most once a day, said naturally
                {
                    pet.Say(result.Reason, 5, speak: false);
                    if (chat.IsOpen) chat.Append(ChatForm.Role.Dino, result.Reason);
                });
        });
    }

    void SetPreset(string id)
    {
        var pr = Personality.Get(id);
        var st = Personality.State.Clone();
        st.Preset = id;
        st.Traits = new(pr.Traits);
        Personality.State = st;
        store.Update(s => s.Activity = pr.Activity);    // playful presets move around more
        brain.RefreshPrompt();
        pet.Celebrate();
        DinoSays($"좋아! 이제 나는 {Personality.ShortLabel(pr)}야! {pr.How}");
    }

    void WhoAmI()
    {
        OpenChat();
        if (brain.Busy) return;
        chat.Append(ChatForm.Role.Me, "🎭 지금 내 성격은?");
        pet.Emote = Emote.Think;
        chat.SetStatus("생각하는 중");
        chat.SetBusy(true);
        brain.Send("지금 네 성격이 어떤지, 그리고 요즘 나한테 맞춰 달라진 점이 있으면 친구 말투로 2~3문장으로 설명해 줘. 숫자는 말하지 마.");
    }

    void ForgetLearned()
    {
        var st = Personality.State.Clone();
        st.Traits = new(Personality.Get(st.Preset).Traits);
        st.Facts = new();
        st.Formal = false;
        st.TurnsSinceTune = 0;
        Personality.State = st;
        brain.RefreshPrompt();
        pet.Say("배운 건 다 잊었어! 처음처럼 다시 알아 갈게 🦖", 4);
    }

    // MARK: Waiting for a quiet moment (computer use)

    void Enqueue(ActionQueue.Item item)
    {
        actions.Add(item);
        announcedWait = false;
        RunQueuedActions();
    }

    /// Every 0.25 s: Esc cancels everything; otherwise run the next step once the user is idle.
    void RunQueuedActions()
    {
        if (actions.Count == 0) return;
        if (ActionQueue.EscapePressed()) { CancelQueued("Esc를 눌러서 예약된 작업을 모두 취소했어."); return; }
        if (actions.Next() is ActionQueue.Item item)
        {
            announcedWait = false;
            pet.Emote = Emote.Think;
            chat.SetStatus(ActionQueue.FriendlyDoing(item.Tool));
            brain.Respond(item.Id, true, item.Input);
            return;
        }
        if (actions.Waiting && !announcedWait)
        {
            announcedWait = true;
            pet.Emote = Emote.Think;
            string msg = $"다 쓰면 내가 할게! ({actions.Count}개 대기 중)";
            chat.SetStatus(msg + " · Esc로 모두 취소");
            if (!chat.IsOpen) pet.Say(msg, 3, speak: false);
        }
    }

    void CancelQueued(string reason)
    {
        var dropped = actions.CancelAll();
        foreach (var item in dropped) brain.Respond(item.Id, false, item.Input);
        announcedWait = false;
        if (reason != null && dropped.Count > 0)
        {
            chat.Append(ChatForm.Role.System, reason);
            pet.Say("알겠어, 안 할게!", 2.5, speak: false);
        }
    }

    // MARK: Custom look (drawn by the AI)

    bool designing;
    (string text, byte[] image)? lastDesign;

    enum DesignCard { None, Ask, Reference, Preview, Failed }
    DesignCard designCard;
    string designQuery;

    /// Look requests: AI check → usage notice (unless turned off) → draw → preview [적용] [취소] [다시 그려 줘].
    void StartDesign(string description, byte[] image, bool confirmed = false)
    {
        if (!store.State.Hatched) { pet.Say("먼저 알에서 나와야 해요!"); return; }
        if (designing) { chat.Append(ChatForm.Role.System, "지금 그리는 중이야. 조금만 기다려 줘!"); return; }
        if (aiStatus != AIStatus.Ok) { EnsureAI(true, () => StartDesign(description, image, confirmed)); return; }
        lastDesign = (description, image);
        if (!chat.IsOpen) OpenChat();
        if (!confirmed && store.State.DesignAsk)
        {
            designCard = DesignCard.Ask;
            chat.ShowCard("🎨 새로 그리는 거라 AI 사용량(토큰)이 조금 들어! 그려 볼까?", "그려 줘", "취소", "그려 줘 · 다음부터 묻지 않기");
            return;
        }
        Draw(null, !store.State.KidMode && Adapter.Active == null);
    }

    void Draw(string reference, bool referenceAllowed)
    {
        if (lastDesign is not { } d) return;
        designing = true;
        chat.HideApproval();
        chat.SetStatus(reference == null ? "새 모습 그리는 중" : "찾은 걸 보고 그리는 중");
        pet.Emote = Emote.Think;
        Designer.Generate(d.text, d.image, SynchronizationContext.Current, o =>
        {
            designing = false;
            pet.Emote = Emote.None;
            chat.SetStatus(null);
            switch (o.Kind)
            {
                case Designer.Kind.Look:
                    Look.Preview = o.Look;                     // the pet shows it right away as a preview
                    DinoSays(o.Note.Length == 0 ? $"짜잔! '{o.Look.Name}' 모습이야. 어때?" : $"{o.Note} 이름은 '{o.Look.Name}'야. 어때?");
                    designCard = DesignCard.Preview;
                    chat.ShowChoice("이 모습으로 바꿀까?");
                    break;
                case Designer.Kind.NeedReference:
                    designQuery = o.Query;
                    designCard = DesignCard.Reference;
                    chat.ShowCard($"🔎 '{o.Query}' 생김새를 웹에서 찾아보고 그려도 될까? (AI 사용량이 조금 더 들어)",
                        "찾아보고 그려 줘", "취소", "그냥 그려 줘", "연결된 AI의 웹 검색 도구(WebSearch/WebFetch)로 생김새만 찾아요.");
                    break;
                default:
                    Look.Preview = null;
                    if (o.Auth)
                    {
                        aiStatus = AIStatus.LoggedOut;
                        pendingAI = () => Draw(reference, referenceAllowed);
                        OfferConnect(AIStatus.LoggedOut);
                        return;
                    }
                    DinoSays(o.Friendly);
                    designCard = DesignCard.Failed;
                    chat.ShowCard(o.Friendly, "다시 그려 줘", "그만할래", null, o.Detail.Length == 0 ? null : o.Detail);
                    break;
            }
        }, referenceAllowed, reference);
    }

    void DesignChoice(DesignCard card, int i)
    {
        switch (card, i)
        {
            case (DesignCard.Ask, 0): Draw(null, !store.State.KidMode && Adapter.Active == null); break;
            case (DesignCard.Ask, 2):
                store.Update(s => s.DesignAsk = false);
                chat.Append(ChatForm.Role.System, "다음부터는 묻지 않고 바로 그릴게. (오른쪽 클릭 → \"그리기 전에 사용량 안내\"로 다시 켤 수 있어)");
                Draw(null, !store.State.KidMode && Adapter.Active == null);
                break;
            case (DesignCard.Reference, 0):
                designing = true;
                chat.SetStatus($"'{designQuery}' 찾아보는 중");
                pet.Emote = Emote.Think;
                Designer.LookUp(designQuery, SynchronizationContext.Current, r =>
                {
                    designing = false;
                    chat.SetStatus(null);
                    if (r == null) chat.Append(ChatForm.Role.System, "찾은 게 없어서 내가 아는 대로 그릴게.");
                    Draw(r, false);
                });
                break;
            case (DesignCard.Reference, 2): Draw(null, false); break;
            case (DesignCard.Preview, 0):
                if (Look.Preview is not CustomLook look) return;
                store.Update(s => s.CustomLook = look);
                lan?.LookChanged();
                Look.Preview = null;
                tray.Icon = Sprite.DinoIcon(32);
                pet.Celebrate();
                DinoSays("이제 이 모습으로 지낼게! 🎨");
                break;
            case (DesignCard.Preview, 2):
            case (DesignCard.Failed, 0):
                Look.Preview = null;
                chat.Append(ChatForm.Role.System, "다시 그리면 AI 사용량이 또 조금 들어.");
                Draw(null, !store.State.KidMode && Adapter.Active == null);
                break;
            default:
                Look.Preview = null;
                chat.Append(ChatForm.Role.System, "원래 모습 그대로 있을게.");
                break;
        }
    }

    void DesignFromMenu()
    {
        if (store.State.Hatched && aiStatus != AIStatus.Ok) { EnsureAI(true, DesignFromMenu); return; }
        using var f = new Form
        {
            Text = "🎨 외형 바꾸기", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(420, 190), Font = new Font("Malgun Gothic", 10f),
        };
        var label = new Label
        {
            Text = "어떤 모습이 좋아? 글로 쓰거나 그림을 골라 줘.\n(예: 파란 고양이, 노란 병아리, 꼬마 로봇)\n대화창에 그림을 끌어다 놓거나 Ctrl+V로 붙여 넣어도 돼요.",
            Left = 14, Top = 10, Width = 392, Height = 66,
        };
        var box = new TextBox { Left = 14, Top = 82, Width = 392, PlaceholderText = "원하는 모습" };
        var make = new Button { Text = "만들기", Left = 14, Top = 140, Width = 80, DialogResult = DialogResult.OK };
        var file = new Button { Text = "그림 파일 고르기…", Left = 100, Top = 140, Width = 130, DialogResult = DialogResult.Yes };
        var clip = new Button { Text = "클립보드 그림", Left = 236, Top = 140, Width = 100, DialogResult = DialogResult.Retry };
        var cancel = new Button { Text = "취소", Left = 342, Top = 140, Width = 64, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(new Control[] { label, box, make, file, clip, cancel });
        f.AcceptButton = make; f.CancelButton = cancel;
        var r = Native.Modal(f);
        string text = box.Text.Trim();
        switch (r)
        {
            case DialogResult.OK:
                if (text.Length > 0) StartDesign(text, null);
                break;
            case DialogResult.Yes:
                using (var open = new OpenFileDialog { Filter = "그림|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp" })
                    if (Native.Modal(open) == DialogResult.OK && Designer.PngDataFromFile(open.FileName) is byte[] png)
                        StartDesign(text.Length > 0 ? text : null, png);
                break;
            case DialogResult.Retry:
                if (!Clipboard.ContainsImage()) { pet.Say("클립보드에 그림이 없어요!", 3, speak: false); break; }
                using (var img = Clipboard.GetImage()) StartDesign(text.Length > 0 ? text : null, Designer.PngData(img));
                break;
        }
    }

    void BackToDino()
    {
        store.Update(s => s.CustomLook = null);
        Look.Preview = null;
        Look.Refresh();
        lan?.LookChanged();
        tray.Icon = Sprite.DinoIcon(32);
        pet.Say("다시 공룡이 됐어! 크앙! 🦖", 3);
    }

    // MARK: Menu

    ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip();
        var s = store.State;
        string title = s.Hatched ? $"🦖 {s.Name} · {Companion.Current.Name} {Companion.HeartsText}" : "🥚 아직 알 속";
        m.Items.Add(new ToolStripMenuItem(title) { Enabled = false });
        if (s.Hatched)
            m.Items.Add(new ToolStripMenuItem($"   함께한 지 {store.AgeDays + 1}일째" + (s.FriendName != null ? $" · 친구 {s.FriendName}" : "")) { Enabled = false });
        m.Items.Add(new ToolStripSeparator());
        if (actions.Count > 0) m.Items.Add(Item($"⏳ 예약된 작업 {actions.Count}개 · 모두 취소", () => CancelQueued("예약된 작업을 모두 취소했어.")));
        m.Items.Add(Item("이야기하기", OpenChat));
        m.Items.Add(Item("🍎 밥 주기", Feed));
        m.Items.Add(Item("여기로 와!", pet.ComeHere));
        m.Items.Add(Item("재우기 / 깨우기", () =>
        {
            if (pet.Mode == Mode.Sleep) pet.Wake();
            else { pet.Say("Zzz… 잘 자!", 2); pet.ForceSleep(); }
        }));
        m.Items.Add(new ToolStripSeparator());

        var size = new ToolStripMenuItem("크기");
        foreach (var (label, v) in new[] { ("작게", 3), ("보통", 4), ("크게", 6) })
        {
            int val = v;
            size.DropDownItems.Add(Item(label, () => { store.Update(x => x.Scale = val); pet.Resized(); }, s.Scale == v));
        }
        m.Items.Add(size);

        var voice = new ToolStripMenuItem("목소리");
        voice.DropDownItems.Add(Item("소리 내어 읽기", () => { store.Update(x => x.Voice = !x.Voice); if (!store.State.Voice) Speaker.Stop(); }, s.Voice));
        var voices = Speaker.Voices();
        if (voices.Count > 0) voice.DropDownItems.Add(new ToolStripSeparator());
        foreach (var v in voices)
        {
            string name = v;
            bool on = s.VoiceName == v || (string.IsNullOrEmpty(s.VoiceName) && v == voices[0]);
            voice.DropDownItems.Add(Item(v, () =>
            {
                store.Update(x => { x.VoiceName = name; x.Voice = true; });
                Speaker.Speak($"안녕! 나는 {store.State.Name}야.");
            }, on));
        }
        m.Items.Add(voice);
        m.Items.Add(Item("효과음", () => store.Update(x => x.Sound = !x.Sound), s.Sound));
        var act = new ToolStripMenuItem("움직임");
        act.DropDownItems.Add(Item("🧍 제자리에 가만히 (기본)", () => store.Update(x => x.StayPut = true), s.StayPut));
        act.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (label, v) in new[] { ("차분하게 돌아다니기", "calm"), ("보통으로 돌아다니기", "normal"), ("신나게 돌아다니기", "lively") })
        {
            string val = v;
            act.DropDownItems.Add(Item(label, () => store.Update(x => { x.Activity = val; x.StayPut = false; }), !s.StayPut && s.Activity == v));
        }
        m.Items.Add(act);
        var move = new ToolStripMenuItem("이동 규칙");
        bool desktop = s.MoveRule == "desktop";
        move.DropDownItems.Add(Item("바닥 (작업 표시줄 위를 걸어요)", () => SetMoveRule("floor"), !desktop));
        move.DropDownItems.Add(Item("전체 (바탕화면 어디든 걸어요)", () => SetMoveRule("desktop"), desktop));
        m.Items.Add(move);
        m.Items.Add(new ToolStripSeparator());
        var persona = new ToolStripMenuItem("🎭 성격");
        foreach (var pr in Personality.Presets)
        {
            string id = pr.Id;
            persona.DropDownItems.Add(Item(pr.Label, () => SetPreset(id), Personality.State.Preset == pr.Id));
        }
        persona.DropDownItems.Add(new ToolStripSeparator());
        persona.DropDownItems.Add(Item("지금 내 성격은?", WhoAmI));
        persona.DropDownItems.Add(Item("배운 것 초기화", ForgetLearned));
        persona.DropDownItems.Add(Item("🧠 대화 기억 지우기…", ForgetChat));
        persona.DropDownItems.Add(Item("대화로 성격 배우기 (AI 사용량 조금)", () => store.Update(x => x.LearnPersonality = !x.LearnPersonality), s.LearnPersonality));
        m.Items.Add(persona);
        if (s.Hatched) m.Items.Add(Item(s.FriendName == null ? "🙋 내 이름 알려 주기…" : "🙋 내 이름 바꾸기…", TellName));
        m.Items.Add(Item("🎨 외형 바꾸기…", DesignFromMenu));
        if (s.CustomLook != null) m.Items.Add(Item("🦖 공룡으로 되돌리기", BackToDino));
        m.Items.Add(Item("성장 장식 보이기 (목도리·날개·왕관)", () => { store.Update(x => x.ShowDecor = !x.ShowDecor); lan?.LookChanged(); }, s.ShowDecor));
        m.Items.Add(Item("그리기 전에 사용량 안내", () => store.Update(x => x.DesignAsk = !x.DesignAsk), s.DesignAsk));
        m.Items.Add(new ToolStripSeparator());
        if (Adapter.Active is AdapterConfig ad)
        {
            m.Items.Add(new ToolStripMenuItem("🖥️ 컴퓨터 조작은 Claude에서만 돼") { Enabled = false });
            m.Items.Add(LanMenu());
            m.Items.Add(new ToolStripMenuItem($"✅ {ad.Name} 연결됨") { Enabled = false });
            m.Items.Add(Item("Claude로 돌아가기", BackToClaude));
        }
        else
        {
            m.Items.Add(Item(s.KidMode ? "🖥️ 컴퓨터 조작 켜기 (보호자 확인)…" : "✅ 컴퓨터 조작 켜짐 — 끄기", ToggleMode));
            if (!s.KidMode) m.Items.Add(Item("실행 전에 매번 묻기", () => store.Update(x => x.ToolsAutoAllow = !x.ToolsAutoAllow), !s.ToolsAutoAllow));
            m.Items.Add(LanMenu());
            m.Items.Add(Item("🔌 AI 연결하기", ConnectFromMenu));
        }
        m.Items.Add(Item($"업데이트 확인 (v{Updater.Current})", () => CheckForUpdate(true)));
        m.Items.Add(Item("이름 바꾸기…", Rename));
        m.Items.Add(Item("알부터 다시 시작…", ResetEgg));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Item("종료", ExitThread));
        return m;
    }

    void SetMoveRule(string rule)
    {
        if (store.State.MoveRule == rule) return;
        store.Update(x => x.MoveRule = rule);
        pet.MoveRuleChanged();
        pet.Say(rule == "desktop" ? "이제 바탕화면 어디든 놀러 갈래! 🦖" : "바닥에서 놀게!", 2.5, speak: false);
    }

    static ToolStripMenuItem Item(string text, Action a, bool check = false)
    {
        var it = new ToolStripMenuItem(text) { Checked = check };
        it.Click += (_, _) => a();
        return it;
    }

    /// Kid mode = chat only. Parent mode (behind a simple parent gate) lets the dinosaur run commands, with approval cards.
    void ToggleMode()
    {
        if (!store.State.KidMode)
        {
            store.Update(s => { s.KidMode = true; s.ToolsAutoAllow = false; });   // turning it on again asks once more
            brain.Reset();
            chat.RefreshHeader();
            chat.Append(ChatForm.Role.System, "컴퓨터 조작을 껐어요. 이제 대화만 할게요.");
            return;
        }
        if (!ParentGate("컴퓨터 조작을 켜면 공룡이 명령 실행과 앱 조작을 할 수 있어요 (처음 한 번 허용하면 그다음부터는 묻지 않고 바로 해요).")) return;
        store.Update(s => s.KidMode = false);
        brain.Reset();
        chat.RefreshHeader();
        chat.Append(ChatForm.Role.System, "이제 컴퓨터 조작을 도와줄 수 있어요. 처음 한 번만 물어보고, 허용하면 그다음부터는 바로 할게요.");
    }

    void Rename()
    {
        string name = Prompt.Ask("공룡 이름 짓기", "새 이름은 다음 대화부터 기억해요.", store.State.Name)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        store.Update(s => s.Name = name);
        brain.Reset();
        chat.RefreshHeader();
        pet.Say($"이제 내 이름은 {name}야!", 3);
    }

    /// Show the last remembered turns when the app starts again.
    void RestoreTranscript()
    {
        var past = ChatLog.Recent(12);
        if (past.Count == 0 || !store.State.Hatched) return;
        chat.Append(ChatForm.Role.System, "— 지난 대화 (다시 켜도 기억하고 있어) —");
        foreach (var e in past) chat.Append(e.r == "user" ? ChatForm.Role.Me : ChatForm.Role.Dino, e.t);
        chat.Append(ChatForm.Role.System, "— 여기까지 —");
    }

    void ForgetChat()
    {
        if (Native.Box("디노가 지금까지 나눈 대화를 잊어요. 이름·우정·성격은 그대로예요.", "대화 기억을 지울까요?",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        ChatLog.Clear();
        brain.Reset();
        chat.ClearTranscript();
        pet.Say("대화 기억을 지웠어. 새로 시작하자! 🦖", 4, speak: false);
    }

    void ResetEgg()
    {
        var r = Native.Box("공룡이 다시 알로 돌아가고 친구 이름, 우정, 대화 기록이 초기화돼요.", "알부터 다시 시작할까요?",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (r != DialogResult.OK) return;
        ChatLog.Clear();
        brain.Reset();
        chat.CloseChat();
        chat.ClearTranscript();
        store.Update(s => { s.Hatched = false; s.BornAt = null; s.FriendName = null; s.NameAsked = false; s.Bond = 0; s.LastFedAt = null; });
        askingName = false;
        pet.StayStill = false;
        pet.ResetToEgg();
    }
}

/// Tiny text-input dialog.
static class Prompt
{
    /// Text height at 96 DPI for a label `width` wide (the form scales everything for the real DPI afterwards).
    static int TextHeight(string text, Font font, int width) =>
        TextRenderer.MeasureText(text ?? "", font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + 6;

    /// `question` (e.g. the parent-gate sum) is shown on its own line, big and bold, under the message.
    public static string Ask(string title, string message, string value, string question = null)
    {
        const int W = 360, pad = 14, inner = W - 2 * pad;
        var font = new Font("Malgun Gothic", 10f);
        var qfont = new Font("Malgun Gothic", 16f, FontStyle.Bold);
        int y = 12;
        var label = new Label { Text = message, Left = pad, Top = y, Width = inner, Font = font };
        label.Height = TextHeight(message, font, inner);
        y += label.Height + 6;
        Label q = null;
        if (!string.IsNullOrEmpty(question))
        {
            q = new Label { Text = question, Left = pad, Top = y, Width = inner, Font = qfont, ForeColor = Color.FromArgb(0x1F, 0x4E, 0x9A) };
            q.Height = TextHeight(question, qfont, inner);
            y += q.Height + 6;
        }
        var box = new TextBox { Text = value, Left = pad, Top = y, Width = inner, Font = font };
        y += 34;
        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, Left = W - pad - 76 - 8 - 76, Top = y, Width = 76, Height = 30, Font = font };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, Left = W - pad - 76, Top = y, Width = 76, Height = 30, Font = font };
        y += 30 + 12;
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(W, y), Font = font,
        };
        f.Controls.Add(label);
        if (q != null) f.Controls.Add(q);
        f.Controls.AddRange(new Control[] { box, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        f.Shown += (_, _) => box.Focus();
        return Native.Modal(f) == DialogResult.OK ? box.Text : null;
    }

    public static string AskLong(string title, string message, string value)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(420, 320), Font = new Font("Malgun Gothic", 10f),
        };
        int lh = TextHeight(message, f.Font, 392);
        var label = new Label { Text = message, Left = 14, Top = 12, Width = 392, Height = lh };
        int top = 12 + lh + 4;
        f.ClientSize = new Size(420, top + 196 + 50);
        var box = new TextBox { Text = value, Left = 14, Top = top, Width = 392, Height = 196, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
        var ok = new Button { Text = "보내기", DialogResult = DialogResult.OK, Left = 246, Top = top + 206, Width = 76, Height = 30 };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, Left = 330, Top = top + 206, Width = 76, Height = 30 };
        f.Controls.AddRange(new Control[] { label, box, ok, cancel });
        f.CancelButton = cancel;
        f.Shown += (_, _) => box.Focus();
        return Native.Modal(f) == DialogResult.OK ? box.Text : null;
    }
}
