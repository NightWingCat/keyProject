using System.Globalization;
using System.Text;

namespace DinoPet;

/// Friendship, growth stages, greetings: the "companion" side of the pet.
public static class Companion
{
    public record Stage(int Level, string Name, int MinBond);

    public static readonly Stage[] Stages =
    {
        new(0, "아기 공룡", 0),
        new(1, "꼬마 공룡", 30),
        new(2, "씩씩한 공룡", 100),
        new(3, "대장 공룡", 250),
    };

    public static Stage StageFor(int bond) => Stages.LastOrDefault(s => bond >= s.MinBond) ?? Stages[0];
    public static Stage Current => StageFor(Store.Shared.State.Bond);

    public static string HeartsText
    {
        get
        {
            int bond = Store.Shared.State.Bond;
            var s = StageFor(bond);
            var next = Stages.FirstOrDefault(x => x.MinBond > bond);
            if (next == null) return "♥♥♥♥♥";
            double p = (double)(bond - s.MinBond) / (next.MinBond - s.MinBond);
            int filled = Math.Min(4, (int)(p * 5));
            return new string('♥', filled + 1) + new string('♡', 4 - filled);
        }
    }

    public enum Reason { Chat, Pet, Feed, Visit }

    /// Adds friendship points (with daily caps). Returns the new stage if it just grew.
    public static Stage AddBond(Reason reason)
    {
        var store = Store.Shared;
        var s = store.State;
        string today = Store.DayKey();
        if (s.BondDay != today) { s.BondDay = today; s.PetToday = 0; s.ChatBondToday = 0; }
        int before = StageFor(s.Bond).Level;
        switch (reason)
        {
            case Reason.Chat:
                if (s.ChatBondToday >= 40) { store.Save(); return null; }
                s.ChatBondToday += 2; s.Bond += 2; break;
            case Reason.Pet:
                if (s.PetToday >= 10) { store.Save(); return null; }
                s.PetToday += 1; s.Bond += 1; break;
            case Reason.Feed: s.Bond += 5; break;
            case Reason.Visit: s.Bond += 3; break;
        }
        store.Save();
        var after = StageFor(s.Bond);
        return after.Level > before ? after : null;
    }

    public static string Friend => Store.Shared.State.FriendName ?? "친구";

    public static bool CanEat => Store.Shared.State.LastFedAt is not DateTime t || (DateTime.UtcNow - t.ToUniversalTime()).TotalHours > 3;

    public static bool IsHungry => Store.Shared.State.LastFedAt is DateTime t
        ? (DateTime.UtcNow - t.ToUniversalTime()).TotalHours > 6
        : Store.Shared.State.Hatched;

    static readonly Random Rng = new();
    static string Pick(params string[] a) => a[Rng.Next(a.Length)];

    public static string Greeting()
    {
        int h = DateTime.Now.Hour;
        string f = Friend;
        if (h >= 5 && h < 11) return Pick($"좋은 아침이야, {f}! ☀️ 잘 잤어?", $"{f}, 일어났구나! 오늘도 같이 놀자!");
        if (h >= 11 && h < 17) return Pick($"안녕 {f}! 오늘 뭐 했어?", $"{f} 왔다! 기다렸어 🦖");
        if (h >= 17 && h < 21) return Pick($"{f}, 저녁이다~ 오늘 하루 어땠어?", $"{f}! 오늘 재밌는 일 있었어?");
        return $"{f}… 밤이 늦었어. 나 졸려 😴 우리 내일 또 놀자!";
    }

    public static bool IsBedtime { get { int h = DateTime.Now.Hour; return h >= 21 || h < 6; } }

    static string TrimPunct(string s) => s.Trim().Trim(s.Where(c => char.IsPunctuation(c) || char.IsWhiteSpace(c) || char.IsSymbol(c)).Distinct().ToArray());

    /// "나는 민수야" → "민수"
    public static string ExtractName(string raw)
    {
        string s = TrimPunct(raw ?? "");
        foreach (var prefix in new[] { "내 이름은 ", "제 이름은 ", "나는 ", "저는 ", "난 ", "전 ", "이름은 " })
            if (s.StartsWith(prefix)) s = s[prefix.Length..];
        foreach (var suffix in new[] { "이라고 해", "라고 해", "입니다", "이에요", "예요", "이야", "야", "요" })
            if (s.EndsWith(suffix) && s.Length > suffix.Length + 1) { s = s[..^suffix.Length]; break; }
        s = TrimPunct(s);
        return s.Length > 10 ? s[..10] : s;
    }

    public static string TimeNote() => DateTime.Now.ToString("tt h'시' m'분'", new CultureInfo("ko-KR"));
}

/// Reads the dinosaur's words aloud with Windows' built-in voices (SAPI).
public static class Speaker
{
    static dynamic voice;
    static bool failed;

    static dynamic Voice
    {
        get
        {
            if (voice != null || failed) return voice;
            try
            {
                var t = Type.GetTypeFromProgID("SAPI.SpVoice");
                voice = t == null ? null : Activator.CreateInstance(t);
                if (voice != null) voice.Rate = 1;
            }
            catch { voice = null; }
            failed = voice == null;
            return voice;
        }
    }

    /// Installed voice names (Korean ones first).
    public static List<string> Voices()
    {
        var list = new List<string>();
        try
        {
            var v = Voice;
            if (v == null) return list;
            var tokens = v.GetVoices();
            for (int i = 0; i < tokens.Count; i++) list.Add((string)tokens.Item(i).GetDescription());
        }
        catch { }
        return list.OrderBy(n => IsKorean(n) ? 0 : 1).ToList();
    }

    static bool IsKorean(string n) => n.Contains("Korean") || n.Contains("한국어") || n.Contains("Heami") || n.Contains("SunHi") || n.Contains("InJoon");

    static void SelectVoice()
    {
        try
        {
            var v = Voice;
            var tokens = v.GetVoices();
            string want = Store.Shared.State.VoiceName;
            dynamic pick = null;
            for (int i = 0; i < tokens.Count; i++)
            {
                var tok = tokens.Item(i);
                string d = tok.GetDescription();
                if (!string.IsNullOrEmpty(want) && d == want) { pick = tok; break; }
                if (pick == null && IsKorean(d)) pick = tok;
            }
            if (pick != null) v.Voice = pick;
        }
        catch { }
    }

    public static void Speak(string text)
    {
        if (!Store.Shared.State.Voice) return;
        string clean = Sanitize(text);
        if (clean.Length == 0) return;
        try
        {
            var v = Voice;
            if (v == null) return;
            SelectVoice();
            v.Speak(clean, 1 | 2);   // async | purge what was playing
        }
        catch { }
    }

    public static void Stop()
    {
        try { if (voice != null) voice.Speak("", 1 | 2); } catch { }
    }

    public static string Sanitize(string text)
    {
        var sb = new StringBuilder();
        foreach (var r in (text ?? "").EnumerateRunes())
        {
            int v = r.Value;
            if (v == 0xFE0F || v == 0x200D) continue;
            if (v >= 0x1F000 || (v >= 0x2300 && v <= 0x23FF) || (v >= 0x2600 && v <= 0x27BF) || (v >= 0x2B00 && v <= 0x2BFF)) continue;
            if (v < 0x10000 && "`*#_~>|[]{}♥♡".Contains((char)v)) continue;
            sb.Append(r.ToString());
        }
        var s = sb.ToString().Replace("\r", " ").Replace("\n", " ");
        if (s.Length > 400) s = s[..400];
        return s.Trim();
    }
}

public static class Sfx
{
    public static void Play(string name)
    {
        if (!Store.Shared.State.Sound) return;
        switch (name)
        {
            case "hero":
            case "grow": System.Media.SystemSounds.Asterisk.Play(); break;
            case "ping": System.Media.SystemSounds.Exclamation.Play(); break;
        }
    }
}
