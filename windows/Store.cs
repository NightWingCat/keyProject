using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DinoPet;

public sealed class PetState
{
    public bool Hatched { get; set; }
    public string Name { get; set; } = "디노";
    public DateTime? BornAt { get; set; }
    public int Scale { get; set; } = 4;
    public bool Sound { get; set; } = true;
    public string SessionId { get; set; }

    // companion
    public string FriendName { get; set; }
    public int Bond { get; set; }
    public DateTime? LastFedAt { get; set; }
    public bool KidMode { get; set; } = true;
    public bool Voice { get; set; } = true;
    public string VoiceName { get; set; } = "";
    public string BondDay { get; set; } = "";
    public int PetToday { get; set; }
    public int ChatBondToday { get; set; }
    public string LastVisitDay { get; set; } = "";
    public string MoveRule { get; set; } = "floor";   // "floor" | "desktop"
    public CustomLook CustomLook { get; set; }          // a look drawn by the AI instead of the dinosaur
    public bool ShowDecor { get; set; } = true;          // growth decorations (scarf, wings, crown)
    public bool DesignAsk { get; set; } = true;          // ask (AI usage notice) before drawing a new look
    public bool LearnPersonality { get; set; } = true;   // background personality tuning calls
    // nearby friend dinos (same LAN)
    public bool LanEnabled { get; set; }
    public string LanName { get; set; }                  // name shown to coworkers
    public bool LanNoticeShown { get; set; }
    public List<LanPeerRecord> LanPeers { get; set; } = new();            // paired dinos (pinned public keys)
    public Dictionary<string, SharedLook> LanLooks { get; set; } = new();  // their looks, by peer id (never our own CustomLook)
    public bool LanShareLook { get; set; } = true;
    public bool LanVisits { get; set; } = true;          // paired friends' dinos stay on my desktop
    public List<string> LanHidden { get; set; } = new();                    // friend dinos hidden on my screen only
    public int LanMaxShown { get; set; } = 3;                               // at most this many friend dinos on screen
    public Dictionary<string, string> LanOutbox { get; set; } = new();      // peer id → encrypted queue for when they're back
    public List<LanPeerRecord> LanPendingUnpair { get; set; } = new();      // "we cut the connection" still to be told
    // external AI adapter (Claude stays the default)
    public string AdapterHash { get; set; }              // SHA-256 of the adapter.json the user approved
    public string AdapterName { get; set; }
    public bool ToolsAutoAllow { get; set; }  // computer control: asked once, allowed → no more approval cards
    public bool NameAsked { get; set; }
    public bool StayPut { get; set; } = true;  // dinos stay where they are unless told to move (come here, feed, play…)
    public Dictionary<string, double[]> LanFriendSpots { get; set; } = new();   // where I put each friend dino (x, y)        // asked for the friend's name once; skipping it doesn't bring the question back
    public string Activity { get; set; } = "normal";     // "calm" | "normal" | "lively"
    public PersonalityState Personality { get; set; } = new();
}

/// A look drawn by the AI: 24 rows of 24 palette characters per frame (same keys as macOS).
public sealed class CustomLook
{
    public string Name { get; set; } = "";
    public List<string> Base { get; set; } = new();
    public List<string> Blink { get; set; } = new();
    public List<string> Walk { get; set; } = new();
    public List<string> Talk { get; set; } = new();
}

/// Saves the pet to %APPDATA%\DinoPet\state.json (same keys as the macOS state file).
public sealed class Store
{
    // Must come before Shared: static fields are set up in text order, and Shared's constructor reads the file
    // with these options. (Before 1.3.1 it came after, so the file was read with no options: every camelCase key
    // was missed, a fresh pet came back on each start and was then saved over the real one.)
    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly Store Shared = new();

    public readonly string Dir;
    readonly string file;
    public PetState State { get; private set; }

    Store()
    {
        Dir = Environment.GetEnvironmentVariable("DINOPET_STATE_DIR")
              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DinoPet");
        Directory.CreateDirectory(Dir);
        file = Path.Combine(Dir, "state.json");
        State = Load(Dir, file);
    }

    /// state.json → last good copy (state.bak.json) → new pet. A file that can't be read is never overwritten:
    /// it is kept as state.broken-<time>.json first. Every good read refreshes state.bak.json.
    public static PetState Load(string dir, string file)
    {
        string bak = Path.Combine(dir, "state.bak.json");
        static PetState Read(string f)
        {
            try
            {
                if (!File.Exists(f)) return null;
                string text = File.ReadAllText(f);
                var s = JsonSerializer.Deserialize<PetState>(text, Opts ?? throw new InvalidOperationException("options not ready"));
                // a file that clearly holds a pet but comes back empty is a misread, not a new pet
                if (s != null && !s.Hatched && s.BornAt == null && text.Contains("\"bornAt\"")) return null;
                return s;
            }
            catch { return null; }
        }
        static PetState Fix(PetState s)
        {
            if (s.BornAt != null) s.Hatched = true;              // hatched once = hatched for good
            if (s.FriendName != null) s.NameAsked = true;
            return s;
        }
        var st = Read(file);
        if (st != null)
        {
            try { File.Copy(file, bak, true); } catch { }
            return Fix(st);
        }
        if (File.Exists(file))
            try { File.Copy(file, Path.Combine(dir, $"state.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true); } catch { }
        return Fix(Read(bak) ?? new PetState());
    }

    /// Change the state and save it.
    public void Update(Action<PetState> edit) { edit(State); Save(); }

    public void Save()
    {
        try
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(State, Opts));
            File.Move(tmp, file, true);
        }
        catch { }
    }

    public int AgeDays => State.BornAt is DateTime b ? Math.Max(0, (DateTime.Today - b.ToLocalTime().Date).Days) : 0;

    public static string DayKey(DateTime? d = null) => (d ?? DateTime.Now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
