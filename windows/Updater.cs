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
    public enum Failure { None, Network, NotFound, NoReleases, NoAsset, BadChecksum, Swap, NoWrite }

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
            if ((int)resp.StatusCode == 404)
            {
                // no published release yet (the repo itself answers) vs. a wrong/missing repo
                using var repoReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}");
                repoReq.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var repoResp = await Http.SendAsync(repoReq);
                int rc = (int)repoResp.StatusCode;
                return (null, rc == 200 ? Failure.NoReleases : rc == 404 ? Failure.NotFound : Failure.Network, "HTTP " + rc);
            }
            if (!resp.IsSuccessStatusCode) return (null, Failure.Network, "HTTP " + (int)resp.StatusCode);
            var rel = ParseRelease(await resp.Content.ReadAsStringAsync());
            if (rel == null) return (null, Failure.Network, "Release 정보를 읽지 못했어요.");
            return (Compare(rel.Version, Current) > 0 ? rel : null, Failure.None, null);
        }
        catch (Exception ex) { return (null, Failure.Network, ex.Message); }
    }

    /// Downloads, verifies SHA256 and swaps the exe in place (see Swap). On success the caller should exit the app.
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
        return Swap(exe, Environment.ProcessPath!);
    }

    /// Old file name next to the running exe ("DinoPet.exe" → "DinoPet.old.exe"; works if the user renamed it).
    public static string OldPath(string target) =>
        Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target) + ".old.exe");

    public static bool CanWrite(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".dinopet-write-test");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// Windows lets a running exe be renamed (not overwritten): rename it to *.old.exe, write the new one in its place,
    /// start it (it waits for this process to quit) and let the caller exit. Any failure puts the old file back.
    public static (Failure, string) Swap(byte[] exe, string target, bool start = true)
    {
        string dir = Path.GetDirectoryName(target)!, old = OldPath(target);
        if (!CanWrite(dir)) return (Failure.NoWrite, dir);
        try { File.Delete(old); } catch { }
        try { File.Move(target, old); } catch (Exception ex) { return (Failure.Swap, ex.Message); }
        try
        {
            File.WriteAllBytes(target, exe);
            if (start)
                Process.Start(new ProcessStartInfo { FileName = target, Arguments = "--after-update", UseShellExecute = false, WorkingDirectory = dir });
            return (Failure.None, null);
        }
        catch (Exception ex)
        {
            try { File.Delete(target); } catch { }
            try { File.Move(old, target); } catch { }
            return (Failure.Swap, ex.Message);
        }
    }

    /// Leftovers from an earlier update.
    public static void Cleanup()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            if (string.IsNullOrEmpty(dir)) return;
            foreach (var f in new[] { OldPath(Environment.ProcessPath!), Path.Combine(dir, "DinoPet.new.exe") })
                try { File.Delete(f); } catch { }
        }
        catch { }
    }

    public static (string, string) Message(Failure f, string detail) => f switch
    {
        Failure.NoReleases => ("아직 공개된 업데이트가 없어요. 지금 버전이 최신이에요 🦖", $"GitHub 저장소 {Repo}에 공개된 Release가 아직 없어요."),
        Failure.NotFound => ("업데이트 저장소를 찾지 못했어요.", $"GitHub 저장소 {Repo}를 찾지 못했어요 (404)."),
        Failure.NoAsset => ("이번 버전에는 Windows용 파일이 없어요.", $"Release에 {WinAsset}와 SHA256SUMS가 있어야 해요."),
        Failure.BadChecksum => ("받은 파일이 이상해서 설치하지 않았어. 안전이 먼저야!", "SHA256이 SHA256SUMS와 달라요."),
        Failure.NoWrite => ("이 폴더에는 내가 직접 새 버전을 넣을 수 없어. 나를 바탕화면이나 내 문서 폴더로 옮겨 두면 다음부터 알아서 업데이트할게!", $"쓰기 권한이 없는 폴더예요: {detail}"),
        Failure.Swap => ("바꿔 끼우다가 문제가 생겼어. 지금 버전은 그대로야.", detail ?? ""),
        _ => ("인터넷 연결을 확인해 줘. 나중에 다시 해 볼게!", detail ?? ""),
    };
}
