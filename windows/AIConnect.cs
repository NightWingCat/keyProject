using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace DinoPet;

/// Is the AI (Claude Code CLI) installed and signed in? Used for the first-run "connect your AI friend" flow.
public enum AIStatus { Missing, LoggedOut, Ok }

public static class AIConnect
{
    /// DINOPET_NO_AI=1 pretends Claude Code is not installed (for testing the first-run flow).
    public static bool Disabled => Environment.GetEnvironmentVariable("DINOPET_NO_AI") == "1";

    public const string InstallGuideUrl = "https://docs.claude.com/en/docs/claude-code/setup";
    public const string InstallCommand = "irm https://claude.ai/install.ps1 | iex";

    /// Interprets `claude auth status` (only the `loggedIn` field is read).
    public static AIStatus Classify(bool found, string output, int exitCode, bool hasApiKey = false)
    {
        if (!found) return AIStatus.Missing;
        if (hasApiKey) return AIStatus.Ok;
        output ??= "";
        int a = output.IndexOf('{'), b = output.LastIndexOf('}');
        if (a >= 0 && b > a)
        {
            try
            {
                if (JsonNode.Parse(output[a..(b + 1)])?["loggedIn"] is JsonValue v && v.TryGetValue(out bool li))
                    return li ? AIStatus.Ok : AIStatus.LoggedOut;
            }
            catch { }
        }
        var l = output.ToLowerInvariant();
        if (l.Contains("unknown command") || l.Contains("unknown option")) return AIStatus.Ok;   // older CLI: errors are caught on the first chat
        return exitCode == 0 ? AIStatus.Ok : AIStatus.LoggedOut;
    }

    /// Does an error from a chat turn mean "not signed in"?
    public static bool IsAuthError(string text)
    {
        var l = (text ?? "").ToLowerInvariant();
        return new[] { "not logged in", "please run /login", "log in", "login", "authenticat", "invalid api key", "api key",
                       "unauthorized", "401", "oauth", "로그인" }.Any(l.Contains);
    }

    static ProcessStartInfo ClaudePsi((string exe, List<string> prefix) found, params string[] args)
    {
        var (exe, prefix) = found;
        var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(exe);
        }
        else psi.FileName = exe;
        foreach (var p in prefix) psi.ArgumentList.Add(p);
        foreach (var p in args) psi.ArgumentList.Add(p);
        return psi;
    }

    /// Checks in the background; `done` runs on the UI thread.
    public static void Check(SynchronizationContext ui, Action<AIStatus> done)
    {
        if (Adapter.Active != null) { ui.Post(_ => done(AIStatus.Ok), null); return; }    // the user's own external AI
        new Thread(() =>
        {
            AIStatus st;
            var found = Brain.FindClaude();
            if (found == null) st = AIStatus.Missing;
            else
            {
                var (output, code) = Run(ClaudePsi(found.Value, "auth", "status"), 20_000);
                st = Classify(true, output, code, !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")));
            }
            ui.Post(_ => done(st), null);
        }) { IsBackground = true }.Start();
    }

    /// Runs the official install script (PowerShell). `done(ok, log tail)` on the UI thread.
    public static void Install(SynchronizationContext ui, Action<bool, string> done)
    {
        new Thread(() =>
        {
            var psi = new ProcessStartInfo { FileName = "powershell.exe", UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", InstallCommand }) psi.ArgumentList.Add(a);
            var (output, code) = Run(psi, 600_000);
            string tail = output.Length > 600 ? output[^600..] : output;
            bool ok = code == 0 && Brain.FindClaude() != null;
            ui.Post(_ => done(ok, tail), null);
        }) { IsBackground = true }.Start();
    }

    /// Opens a console window that runs `claude auth login` (sign-in happens in the browser).
    public static bool OpenLogin()
    {
        var found = Brain.FindClaude();
        if (found == null) return false;
        var (exe, prefix) = found.Value;
        string Q(string s) => "\"" + s + "\"";
        string cmdline = string.Join(" ", new[] { Q(exe) }.Concat(prefix.Select(Q)).Append("auth").Append("login"));
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/k \"chcp 65001 >nul & echo DinoPet: Claude에 로그인해요. 브라우저가 열리면 로그인하고, 끝나면 이 창을 닫아 주세요. & echo. & " + cmdline + "\"",
                UseShellExecute = true,
            });
            return true;
        }
        catch { return false; }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }

    static (string, int) Run(ProcessStartInfo psi, int timeoutMs)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);
        try
        {
            using var p = Process.Start(psi);
            p.StandardInput.Close();
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return ("시간이 너무 오래 걸렸어요.", -1); }
            return ((o.Wait(3000) ? o.Result : "") + (e.Wait(1000) ? e.Result : ""), p.ExitCode);
        }
        catch (Exception ex) { return (ex.Message, -1); }
    }
}
