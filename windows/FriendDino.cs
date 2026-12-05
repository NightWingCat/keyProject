namespace DinoPet;

/// Which paired friends get a dino on my screen: not hidden, in pairing order, at most `max`.
public static class FriendDinos
{
    public static List<string> Shown(IEnumerable<string> paired, ICollection<string> hidden, int max, bool enabled) =>
        enabled ? paired.Where(id => !hidden.Contains(id)).Take(Math.Max(0, max)).ToList() : new List<string>();
}

/// A paired friend's dino that lives on my desktop next to my own dino.
/// Online: wanders and plays near my dino (moves only — never uses my AI). Away: sleeps beside my dino (Zzz, faded).
/// Right-click: message / file / task / hide / disconnect. Leaves only when hidden or disconnected.
public sealed class FriendDino : Form
{
    public string Id { get; }
    public string FriendName { get; private set; }
    public bool Online { get; private set; }
    public Func<FriendDino, ContextMenuStrip> MenuFor;
    public Action<FriendDino> Clicked;
    public Func<string> Activity = () => "normal";
    public Action<FriendDino> Moved;
    /// Put somewhere by the user (dragged): stays there.
    public bool Pinned { get; private set; }
    public double[] Spot => new[] { x, y };
    bool Still => Pinned || Store.Shared.State.StayPut;
    Point? dragStart; double dragX, dragY; bool dragged;

    SharedLook look;
    readonly Func<Rectangle> target;
    readonly PictureBox pic = new();
    readonly Label tag = new(), bubble = new(), zzz = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 33 };
    static readonly Color Key = Color.FromArgb(255, 0, 255);
    static readonly Random Rng = new();
    readonly int size, w, h;
    double t = Rng.NextDouble() * 3, nextGoal, hopUntil, bubbleUntil;
    double x, y, goal;
    bool facingRight = true;
    Action leaving;

    public FriendDino(string id, string name, SharedLook look, bool online, Func<Rectangle> target, double[] spot = null)
    {
        Id = id; FriendName = name; this.look = look; Online = online; this.target = target;
        double k = DeviceDpi / 96.0;
        size = (int)(60 * k); w = (int)(220 * k); h = size + (int)(84 * k);
        var tr = target();
        var wa = Screen.FromRectangle(tr).WorkingArea;
        if (spot is { Length: 2 } && Screen.AllScreens.Any(sc => sc.Bounds.Contains((int)spot[0] + size / 2, (int)spot[1] + size / 2)))
        {
            x = spot[0]; y = spot[1]; Pinned = true;                    // where the user left it
        }
        else if (Store.Shared.State.StayPut)
        {
            bool right = tr.Right + 10 + size <= wa.Right;             // appear right beside my dino
            x = Math.Clamp(right ? tr.Right + 4.0 : tr.X - size - 4.0, wa.Left, wa.Right - size);
            y = tr.Bottom - size;
        }
        else
        {
            bool fromLeft = tr.X + tr.Width / 2 > wa.X + wa.Width / 2;
            x = fromLeft ? wa.Left - size : wa.Right;          // walk in from the near edge
            y = tr.Bottom - size;
        }
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Key;
        TransparencyKey = Key;
        Size = new Size(w, h);
        pic.SizeMode = PictureBoxSizeMode.StretchImage;
        pic.Bounds = new Rectangle((w - size) / 2, h - size, size, size);
        pic.BackColor = Key;
        pic.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            dragStart = Cursor.Position; dragX = x; dragY = y; dragged = false;
        };
        pic.MouseMove += (_, e) =>                          // pick the friend dino up and move it, like mine
        {
            if (dragStart is not Point st || e.Button != MouseButtons.Left) return;
            var p = Cursor.Position;
            if (Math.Abs(p.X - st.X) + Math.Abs(p.Y - st.Y) > 4) dragged = true;
            if (!dragged) return;
            x = dragX + p.X - st.X; y = dragY + p.Y - st.Y;
            Pinned = true;
            Place(0);
        };
        pic.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) { if (MenuFor?.Invoke(this) is ContextMenuStrip m) Native.ShowMenu(m, Cursor.Position); return; }
            if (e.Button != MouseButtons.Left || dragStart == null) return;
            dragStart = null;
            if (dragged) Moved?.Invoke(this); else Clicked?.Invoke(this);
        };
        tag.AutoSize = false;
        tag.TextAlign = ContentAlignment.MiddleCenter;
        tag.Font = new Font("Malgun Gothic", 8f, FontStyle.Bold);
        tag.ForeColor = Color.White;
        tag.BackColor = Color.FromArgb(0x2B, 0x31, 0x3C);
        bubble.BackColor = Color.White;
        bubble.ForeColor = Color.Black;
        bubble.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
        bubble.Bounds = new Rectangle(4, 2, w - 8, (int)(58 * k));
        bubble.Visible = false;
        zzz.Text = "Zzz";
        zzz.AutoSize = true;
        zzz.Font = new Font("Malgun Gothic", 10f, FontStyle.Bold);
        zzz.ForeColor = Color.FromArgb(0x9C, 0xC8, 0xFF);
        zzz.BackColor = Key;
        Controls.Add(pic); Controls.Add(tag); Controls.Add(bubble); Controls.Add(zzz);
        RefreshTag();
        Place(0);
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000; return cp; }   // TOOLWINDOW | NOACTIVATE
    }

    public void SetState(string name, SharedLook newLook, bool online)
    {
        bool woke = online && !Online;
        FriendName = name; look = newLook; Online = online;
        RefreshTag();
        if (woke) { Say("다시 왔어! 🦖", 3); hopUntil = t + 1.5; }
    }

    public void Say(string text, double seconds = 7)
    {
        bubble.Text = text.Length > 120 ? text[..120] : text;
        bubbleUntil = t + seconds;
    }

    /// Walks off the screen (disconnected or hidden), then closes.
    public void WalkAway(string text, Action done)
    {
        if (text != null) Say(text, 3);
        leaving = done ?? (() => { });
    }

    void RefreshTag()
    {
        tag.Text = Online ? FriendName : $"{FriendName} · 자리 비움";
        var sz = TextRenderer.MeasureText(tag.Text, tag.Font);
        int tw = Math.Min(w, sz.Width + 10);
        tag.Bounds = new Rectangle((w - tw) / 2, h - size - sz.Height - 4, tw, sz.Height + 2);
    }

    void Place(int hop) => Location = new Point((int)x - (w - size) / 2, (int)y - (h - size) - hop);

    void Tick()
    {
        const double dt = 0.033;
        t += dt;
        var tr = target();
        var wa = Screen.FromRectangle(tr).WorkingArea;
        bool walking = false; int hop = 0;
        var (speed, lo, hi) = Activity() switch { "calm" => (40.0, 8.0, 14.0), "lively" => (95.0, 3.0, 6.0), _ => (60.0, 5.0, 9.0) };
        double k = DeviceDpi / 96.0;
        if (leaving != null)
        {
            int dir = x + size / 2 < wa.X + wa.Width / 2 ? -1 : 1;
            x += dir * 80 * k * dt;
            facingRight = dir > 0;
            walking = true;
            if (x < wa.Left - size - 10 || x > wa.Right + 10) { var d = leaving; leaving = null; timer.Stop(); Close(); Dispose(); d(); return; }
        }
        else if (Still)                                         // stays put: only turns and hops in place
        {
            facingRight = tr.X + tr.Width / 2 > x + size / 2;
            if (t < hopUntil) hop = (int)(Math.Abs(Math.Sin(t * 7)) * 9 * k);
        }
        else if (Online)
        {
            if (t >= nextGoal)                                  // pick a new spot near my dino
            {
                int side = Rng.Next(2) == 0 ? -1 : 1;
                goal = tr.X + tr.Width / 2 + side * (70 + Rng.NextDouble() * 150) * k - size / 2;
                nextGoal = t + lo + Rng.NextDouble() * (hi - lo);
                if (Rng.Next(3) == 0) hopUntil = t + 1.2;
            }
            double g = Math.Clamp(goal, wa.Left, wa.Right - size);
            if (Math.Abs(g - x) > 2)
            {
                x += Math.Sign(g - x) * Math.Min(speed * k * dt, Math.Abs(g - x));
                facingRight = g > x;
                walking = true;
            }
            else facingRight = tr.X + tr.Width / 2 > x + size / 2;
            if (t < hopUntil) hop = (int)(Math.Abs(Math.Sin(t * 7)) * 9 * k);
        }
        else                                                    // away: nap right next to my dino
        {
            double g = Math.Clamp(tr.X - size - 4, wa.Left, wa.Right - size);
            if (Math.Abs(g - x) > 2) { x += Math.Sign(g - x) * Math.Min(50 * k * dt, Math.Abs(g - x)); facingRight = g > x; walking = true; }
        }
        if (!Still && leaving == null) y += (tr.Bottom - size - y) * 0.15;   // floor or desktop rule: follow my dino's height
        bool asleep = !Online && !walking && leaving == null;
        Opacity = asleep ? 0.6 : 1;
        zzz.Visible = asleep;
        if (asleep) zzz.Location = new Point(w / 2 + size / 4, h - size - (int)(8 * k) + (int)(Math.Sin(t * 2) * 3));
        bubble.Visible = t < bubbleUntil;
        var old = pic.Image;
        pic.Image = look.Image(4, walking && (int)(t * 6) % 2 == 0, !facingRight);
        old?.Dispose();
        Place(hop);
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); base.OnFormClosed(e); }
}
