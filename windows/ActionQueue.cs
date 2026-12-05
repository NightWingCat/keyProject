using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DinoPet;

/// Approved computer-use steps that press keys or click wait here until the user has stopped
/// typing / moving the mouse for a moment, so the dinosaur's input never mixes with theirs.
public sealed class ActionQueue
{
    public sealed record Item(string Id, string Tool, JsonNode Input, string Summary);

    readonly List<Item> items = new();
    public double QuietSeconds = 1.5;
    /// Seconds since the last keyboard/mouse input (injectable for tests).
    public Func<double> IdleSeconds = SystemIdleSeconds;

    public int Count => items.Count;
    public void Add(Item item) => items.Add(item);

    /// The next step to run, if the user has been quiet long enough.
    public Item Next()
    {
        if (items.Count == 0 || IdleSeconds() < QuietSeconds) return null;
        var first = items[0];
        items.RemoveAt(0);
        return first;
    }

    public bool Waiting => items.Count > 0 && IdleSeconds() < QuietSeconds;

    public List<Item> CancelAll() { var all = items.ToList(); items.Clear(); return all; }

    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);

    public static double SystemIdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 999;
        return unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0;
    }

    /// Esc held down right now (polled; works while other apps have focus).
    public static bool EscapePressed() => (GetAsyncKeyState(0x1B) & 0x8000) != 0;

    /// Steps that simulate keyboard/mouse input (and so must not collide with the user's own).
    public static bool NeedsQuiet(string tool, JsonNode input)
    {
        if (input?["command"] is not JsonValue v || !v.TryGetValue(out string cmd)) return false;
        cmd = cmd.ToLowerInvariant();
        bool mac = cmd.Contains("system events") && new[] { "keystroke", "key code", "click" }.Any(cmd.Contains);
        string[] tools = { "cliclick", "xdotool", "sendkeys", "mouse_event", "keybd_event", "sendinput", "setcursorpos", "appactivate" };
        return mac || tools.Any(cmd.Contains);
    }

    /// Tool name → friendly words (no commands, paths or coordinates). Same words as macOS.
    public static string Friendly(string tool) => tool switch
    {
        "Read" or "Glob" or "Grep" or "LS" => "살펴보기",
        "Bash" or "PowerShell" => "컴퓨터에서 하기",
        "Write" or "Edit" or "MultiEdit" or "NotebookEdit" => "적기",
        "WebFetch" or "WebSearch" => "찾아보기",
        _ => "작업하기",
    };
    public static string FriendlyDoing(string tool) => tool switch
    {
        "Read" or "Glob" or "Grep" or "LS" => "살펴보는 중",
        "Bash" or "PowerShell" => "컴퓨터에서 하는 중",
        "Write" or "Edit" or "MultiEdit" or "NotebookEdit" => "적는 중",
        "WebFetch" or "WebSearch" => "찾아보는 중",
        _ => "작업 중",
    };
}
