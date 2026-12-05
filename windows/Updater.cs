using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DinoPet;

/// Auto-update from GitHub Releases (public repo, no login needed).
/// Release assets: DinoPet-mac.zip, DinoPet-win-x64.exe, SHA256SUMS. The state file is never touched.
public static class Updater
{
    public const string Repo = "NightWingCat/keyProject";
    public const string WinAsset = "DinoPet-win-x64.exe";

    public sealed record Release(string Version, string Notes, Dictionary<string, string> Assets);
    public enum Failure { None, Network, NotFound, NoAsset, BadChecksum, Swap }

    public static string Current => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// "v1.2.10" > "1.2.9"; missing parts count as 0; pre-release suffixes are ignored.
    public static int Compare(string a, string b)
    {
        static int[] Parts(string s)
        {
            s = (s ?? "").Trim().TrimStart('v', 'V');
            int cut = s.IndexOfAny(new[] { '-', '+' });
            if (cut >= 0) s = s[..cut];
            return s.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => int.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out int n) ? n : 0).ToArray();
        }
        var x = Parts(a); var y = Parts(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
            if (p != q) return p < q ? -1 : 1;
        }
        return 0;
    }

    public static Release ParseRelease(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || o["tag_name"] is not JsonValue t) return null;
            if ((bool?)o["draft"] == true || (bool?)o["prerelease"] == true) return null;
            var assets = new Dictionary<string, string>();
            if (o["assets"] is JsonArray arr)
                foreach (var a in arr)
                    if ((string)a?["name"] is string n && (string)a?["browser_download_url"] is string u) assets[n] = u;
            string body = (string)o["body"] ?? "";
            return new Release(t.ToString(), body.Length > 400 ? body[..400] : body, assets);
        }
        catch { return null; }
    }

    /// `sha256sum` format: "<hex>  <name>" per line.
    public static Dictionary<string, string> ParseSums(string text)
    {
        var d = new Dictionary<string, string>();
        foreach (var line in (text ?? "").Split('\n'))
        {
            var f = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 2 || f[0].Length != 64) continue;
            d[f[^1].TrimStart('*')] = f[0].ToLowerInvariant();
        }
        return d;
    }

    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static bool Verify(byte[] data, string name, Dictionary<string, string> sums) =>
        sums.TryGetValue(name, out var want) && Sha256(data) == want;

    /// Running from a git checkout (pulled with Fork)? Then updates come from git, not from here.
    public static bool IsGitCheckout(string exePath = null)
    {
        var d = Path.GetDirectoryName(exePath ?? Environment.ProcessPath ?? "");
        while (!string.IsNullOrEmpty(d))
        {
            if (Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git"))) return true;
            d = Path.GetDirectoryName(d);
        }
        return false;
    }

    static readonly HttpClient Http = MakeClient();
    static HttpClient MakeClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("DinoPet-updater");
        return h;
    }

    /// Latest release when newer (null when up to date), or a failure.
    public static async Task<(Release, Failure, string)> Check()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req);
            if ((int)resp.StatusCode == 404) return (null, Failure.NotFound, "404");
            if (!resp.IsSuccessStatusCode) return (null, Failure.Network, "HTTP " + (int)resp.StatusCode);
            var rel = ParseRelease(await resp.Content.ReadAsStringAsync());
            if (rel == null) return (null, Failure.Network, "Release 정보를 읽지 못했어요.");
            return (Compare(rel.Version, Current) > 0 ? rel : null, Failure.None, null);
        }
        catch (Exception ex) { return (null, Failure.Network, ex.Message); }
    }

    /// Downloads, verifies SHA256, then starts a small script that swaps the exe after this process exits.
    /// On success the caller should exit the app.
    public static async Task<(Failure, string)> Install(Release rel)
    {
        if (!rel.Assets.TryGetValue(WinAsset, out var exeUrl) || !rel.Assets.TryGetValue("SHA256SUMS", out var sumsUrl)) return (Failure.NoAsset, null);
        byte[] exe; Dictionary<string, string> sums;
        try
        {
            sums = ParseSums(await Http.GetStringAsync(sumsUrl));
            exe = await Http.GetByteArrayAsync(exeUrl);
        }
        catch (Exception ex) { return (Failure.Network, ex.Message); }
        if (!Verify(exe, WinAsset, sums)) return (Failure.BadChecksum, null);
        try
        {
            string target = Environment.ProcessPath!;
            string dir = Path.GetDirectoryName(target)!;
            string fresh = Path.Combine(dir, "DinoPet.new.exe"), old = Path.Combine(dir, "DinoPet.old.exe");
            File.WriteAllBytes(fresh, exe);
            int pid = Environment.ProcessId;
            string script = $"""
            @echo off
            :wait
            tasklist /FI "PID eq {pid}" 2>nul | find "{pid}" >nul && (timeout /t 1 /nobreak >nul & goto wait)
            del /f /q "{old}" 2>nul
            move /y "{target}" "{old}" >nul || goto fail
            move /y "{fresh}" "{target}" >nul || (move /y "{old}" "{target}" >nul & goto fail)
            start "" "{target}"
            exit /b 0
            :fail
            del /f /q "{fresh}" 2>nul
            start "" "{target}"
            """;
            string cmd = Path.Combine(Path.GetTempPath(), "DinoPet-update.cmd");
            File.WriteAllText(cmd, script.Replace("\n", "\r\n"), new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/c \"" + cmd + "\"",
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            });
            return (Failure.None, null);
        }
        catch (Exception ex) { return (Failure.Swap, ex.Message); }
    }

    /// Leftovers from an earlier update.
    public static void Cleanup()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            if (string.IsNullOrEmpty(dir)) return;
            foreach (var f in new[] { "DinoPet.old.exe", "DinoPet.new.exe" })
                try { File.Delete(Path.Combine(dir, f)); } catch { }
        }
        catch { }
    }

    public static (string, string) Message(Failure f, string detail) => f switch
    {
        Failure.NotFound => ("아직 올라온 업데이트가 없어요.", $"GitHub 저장소 {Repo}의 Release를 찾지 못했어요 (404)."),
        Failure.NoAsset => ("이번 버전에는 Windows용 파일이 없어요.", $"Release에 {WinAsset}와 SHA256SUMS가 있어야 해요."),
        Failure.BadChecksum => ("받은 파일이 이상해서 설치하지 않았어. 안전이 먼저야!", "SHA256이 SHA256SUMS와 달라요."),
        Failure.Swap => ("바꿔 끼우다가 문제가 생겼어. 지금 버전은 그대로야.", detail ?? ""),
        _ => ("인터넷 연결을 확인해 줘. 나중에 다시 해 볼게!", detail ?? ""),
    };
}
