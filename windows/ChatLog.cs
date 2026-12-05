using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace DinoPet;

/// One remembered line of the conversation. r = "user" or "dino".
public sealed record ChatEntry(string r, string t, DateTime at);

/// The conversation kept on disk (<state>/chatlog.json), so the dino remembers after a restart
/// with whichever AI is connected: Claude gets the recent turns in its prompt (and can Read the file
/// for older ones), an external AI gets them as earlier messages. Never sent anywhere else.
public static class ChatLog
{
    public const int MaxEntries = 300, MaxChars = 4000;
    static List<ChatEntry> cache;
    static string cachePath;

    public static string FilePath => Path.Combine(Store.Shared.Dir, "chatlog.json");

    public static List<ChatEntry> All()
    {
        if (cache != null && cachePath == FilePath) return cache;
        List<ChatEntry> list = null;
        try { if (File.Exists(FilePath)) list = JsonSerializer.Deserialize<List<ChatEntry>>(File.ReadAllText(FilePath)); } catch { }
        cache = list ?? new List<ChatEntry>(); cachePath = FilePath;
        return cache;
    }

    public static void Add(bool user, string text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return;
        var list = new List<ChatEntry>(All()) { new(user ? "user" : "dino", t.Length > MaxChars ? t[..MaxChars] : t, DateTime.UtcNow) };
        if (list.Count > MaxEntries) list.RemoveRange(0, list.Count - MaxEntries);
        Save(list);
    }

    public static void Clear() => Save(new List<ChatEntry>());

    static void Save(List<ChatEntry> list)
    {
        cache = list; cachePath = FilePath;
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list), new UTF8Encoding(false));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }

    public static List<ChatEntry> Recent(int n) { var a = All(); return a.Skip(Math.Max(0, a.Count - n)).ToList(); }

    /// Earlier turns as adapter messages (oldest first).
    public static List<(string role, string content)> Messages(IEnumerable<ChatEntry> entries) =>
        entries.Select(e => (e.r == "user" ? "user" : "assistant", e.t.Length > 600 ? e.t[..600] : e.t)).ToList();

    /// Added to Claude's system prompt when it starts without a resumable session.
    public static string MemoryNote(IReadOnlyList<ChatEntry> entries, string friend, string filePath)
    {
        if (entries.Count == 0) return "";
        var sb = new StringBuilder($"\n\n[지난 대화 기억] 예전에 {friend}와 나눈 대화 중 최근 부분이야(오래된 것부터). 자연스럽게 기억하고 이어 가. 그대로 다시 읊지는 마.\n");
        foreach (var e in entries)
        {
            string t = (e.t.Length > 300 ? e.t[..300] : e.t).Replace("\r", " ").Replace("\n", " ");
            sb.Append($"- {e.at.ToLocalTime():M/d HH:mm} {(e.r == "user" ? friend : "디노")}: {t}\n");
        }
        if (filePath != null) sb.Append($"더 오래된 대화 전체는 이 파일에 있어(JSON, r=user/dino, t=내용): {filePath}. 예전 이야기를 물으면 Read로 찾아봐.\n");
        return sb.ToString();
    }
}
