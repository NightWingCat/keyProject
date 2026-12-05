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
    public enum Failure { None, Network, RateLimited, NotFound, NoReleases, NoAsset, BadChecksum, Swap, NoWrite }

    /// GitHub answers 403/429 when too many requests came from this network: not a connection problem.
    public static (Failure, string) HttpFailure(int code) =>
        code == 403 || code == 429 ? (Failure.RateLimited, $"HTTP {code} (요청 한도 초과)") : (Failure.Network, "HTTP " + code);

    /// The update steps shown in the progress window (download → SHA256 → swap → restart).
    public enum Step { Download = 1, Verify, Swap, Restart }

    public static string StepTitle(Step s) => s switch
    {
        Step.Download => "새 버전 내려받는 중",
        Step.Verify => "안전한 파일인지 확인하는 중 (SHA256)",
        Step.Swap => "새 버전으로 바꾸는 중",
        _ => "다시 켜는 중",
    };

    /// Overall 0…1 for a step at `fraction` 0…1 (download is the long one: 0–80%).
    public static double Overall(Step s, double fraction)
    {
        double f = Math.Clamp(fraction, 0, 1);
        return s switch
        {
            Step.Download => 0.8 * f,
            Step.Verify => 0.8 + 0.05 * f,
            Step.Swap => 0.85 + 0.1 * f,
            _ => 0.95 + 0.05 * f,
        };
    }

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
            if (!resp.IsSuccessStatusCode) { var (hf, hd) = HttpFailure((int)resp.StatusCode); return (null, hf, hd); }
            var rel = ParseRelease(await resp.Content.ReadAsStringAsync());
            if (rel == null) return (null, Failure.Network, "Release 정보를 읽지 못했어요.");
            return (Compare(rel.Version, Current) > 0 ? rel : null, Failure.None, null);
        }
        catch (Exception ex) { return (null, Failure.Network, ex.Message); }
    }

    /// Downloads, verifies SHA256 and swaps the exe in place (see Swap). On success the caller should exit the app.
    /// `progress` gets (step, 0…1 within the step) on the UI thread's context.
    public static async Task<(Failure, string)> Install(Release rel, IProgress<(Step, double)> progress = null)
    {
        if (!rel.Assets.TryGetValue(WinAsset, out var exeUrl) || !rel.Assets.TryGetValue("SHA256SUMS", out var sumsUrl)) return (Failure.NoAsset, null);
        byte[] exe; Dictionary<string, string> sums;
        progress?.Report((Step.Download, 0));
        try
        {
            using (var sr = await Http.GetAsync(sumsUrl))
            {
                if (!sr.IsSuccessStatusCode) return HttpFailure((int)sr.StatusCode);
                sums = ParseSums(await sr.Content.ReadAsStringAsync());
            }
            using var resp = await Http.GetAsync(exeUrl, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode) return HttpFailure((int)resp.StatusCode);
            long total = resp.Content.Headers.ContentLength ?? 0;
            using var src = await resp.Content.ReadAsStreamAsync();
            using var ms = new MemoryStream(total > 0 ? (int)Math.Min(total, int.MaxValue) : 0);
            var buf = new byte[81920];
            int n; long got = 0, lastReport = 0;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                ms.Write(buf, 0, n);
                got += n;
                if (total > 0 && got - lastReport > total / 200) { lastReport = got; progress?.Report((Step.Download, (double)got / total)); }
            }
            exe = ms.ToArray();
        }
        catch (Exception ex) { return (Failure.Network, ex.Message); }
        progress?.Report((Step.Download, 1));
        progress?.Report((Step.Verify, 0));
        if (!Verify(exe, WinAsset, sums)) return (Failure.BadChecksum, null);
        progress?.Report((Step.Verify, 1));
        progress?.Report((Step.Swap, 0));
        var result = Swap(exe, Environment.ProcessPath!);
        if (result.Item1 == Failure.None) { progress?.Report((Step.Swap, 1)); progress?.Report((Step.Restart, 0.5)); }
        return result;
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
        Failure.RateLimited => ("GitHub이 잠깐 바빠요. 잠시 후 다시 시도해 줘! 🦖", (detail ?? "요청 한도 초과") + " — 조금 기다렸다가 다시 '업데이트 확인'을 눌러 주세요."),
        _ => ("인터넷 연결을 확인해 줘. 나중에 다시 해 볼게!", detail ?? ""),
    };
}
