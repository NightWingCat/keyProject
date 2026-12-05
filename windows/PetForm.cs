using System.Drawing;

namespace DinoPet;

public enum Mode { Egg, Hatching, Idle, Walk, Sleep, Drag, Air, Eat, Spin, Look }
public enum Emote { None, Think, Bang, Heart, Sleep }

/// The transparent always-on-top window the dinosaur lives in, plus its behaviour.
/// Coordinates are screen pixels, y grows downward. Velocities: vy > 0 means up.
public sealed class PetForm : Form
{
    // Canvas in sprite units: the 24x24 sprite sits at (4, 6), leaving room above for emotes.
    const int CanvasW = 32, CanvasH = 30;
    const double SpriteX = 4, SpriteY = 6;

    public readonly BubbleForm Bubble = new();
    public Action OnPetClick, OnPetted, OnAte, OnHatched, OnMoved;
    public Func<ContextMenuStrip> MenuProvider;

    public Mode Mode { get; private set; } = Mode.Idle;
    public Emote Emote = Emote.None;
    public DateTime TalkingUntil = DateTime.MinValue;
    public bool StayStill;          // (kept for compatibility; the pet now keeps playing while the chat is open)
    /// While the chat is open the pet plays within ~300 px of this point (screen px, window origin).
    public PointF? Leash;

    double px, py;              // window top-left (screen px)
    double vx, vy;
    bool facingRight = true;
    double modeTime, idleFor = 3, walkTarget, clock;
    double walkTargetY;         // desktop rule: walks in 2D toward (walkTarget, walkTargetY)
    double speedMul = 1;        // 1 = walk, ~2.6 = run
    int hopsLeft;               // bouncy hop series
    bool chasing; double chaseUntil;
    double restY = double.NaN;  // desktop rule: the height the dino stands at
    DateTime lastInteraction = DateTime.Now;
    double celebrateUntil, lastPet = -10;
    int crack;
    double eggTimer, wobbleUntil;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 33 };
    readonly Random rng = new();

    // mouse
    Point downScreen; double downX, downY; bool mouseDown, dragging;
    bool eggHeld;               // the egg is being carried: it moves but stays an egg (no hatch skip)
    Point? lastMove; double strokeDistance;

    public PetForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Mode = Store.Shared.State.Hatched ? Mode.Idle : Mode.Egg;
        timer.Tick += (_, _) => Tick(0.033);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    /// Screen pixels per sprite pixel (size setting × display scaling).
    public int S => Math.Max(1, (int)Math.Round(Store.Shared.State.Scale * DeviceDpi / 96.0));

    public void Start()
    {
        var wa = CurrentScreen().WorkingArea;
        px = wa.Left + wa.Width / 2.0 - CanvasW * S / 2.0;
        py = GroundY();
        Show();
        Render();
        timer.Start();
        if (Mode == Mode.Egg)
            After(1000, () => Say("톡… 톡… 알이 움직여요. 살살 눌러 보세요!", 6));
    }

    public static void After(int ms, Action a)
    {
        var t = new System.Windows.Forms.Timer { Interval = Math.Max(1, ms) };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); a(); };
        t.Start();
    }

    Screen CurrentScreen() => Screen.FromPoint(new Point((int)(px + CanvasW * S / 2.0), (int)(py + CanvasH * S / 2.0)));

    /// Window y while standing on the bottom of the work area (sprite feet row = canvas row 28).
    double GroundY() => CurrentScreen().WorkingArea.Bottom - (CanvasH - 1) * S;

    /// "floor": walk along the bottom of the work area. "desktop": roam the whole desktop in 2D.
    static bool Desktop => Store.Shared.State.MoveRule == "desktop";

    /// Highest and lowest window y the dino may stand at.
    (double top, double bottom) StandRange()
    {
        var wa = CurrentScreen().WorkingArea;
        return (wa.Top - SpriteY * S, GroundY());
    }

    /// Where the dino stands when not jumping: the floor, or (desktop rule) wherever it was put down.
    double RestY()
    {
        if (!Desktop || double.IsNaN(restY)) return GroundY();
        var (top, bottom) = StandRange();
        return Math.Max(top, Math.Min(restY, bottom));
    }

    /// Called when the move rule changes from the menu.
    public void MoveRuleChanged()
    {
        restY = py;
        if (Mode == Mode.Walk) SetMode(Mode.Idle);
        if (!Desktop && Mode is Mode.Idle or Mode.Sleep) { vx = vy = 0; SetMode(Mode.Air); }   // drop to the floor
    }
    double FeetX => px + (SpriteX + 12) * S;

    public Rectangle SpriteRect => new((int)(px + SpriteX * S), (int)(py + SpriteY * S), 24 * S, 24 * S);

    public void Resized()
    {
        if (Mode != Mode.Drag && Mode != Mode.Air) py = RestY();
        Render();
    }

    // MARK: Speech

    public void Say(string text, double seconds = 4, bool speak = true)
    {
        Bubble.ShowText(text, SpriteRect, seconds);
        if (speak) Speaker.Speak(text);
    }

    public void Celebrate() { celebrateUntil = clock + 1.6; Sfx.Play("grow"); }

    public void Petted()
    {
        if (!(Mode is Mode.Idle or Mode.Walk or Mode.Sleep or Mode.Look or Mode.Spin) || clock - lastPet <= 3) return;
        lastPet = clock;
        lastInteraction = DateTime.Now;
        if (Mode is Mode.Sleep or Mode.Walk or Mode.Look or Mode.Spin) { chasing = false; speedMul = 1; SetMode(Mode.Idle); }
        Emote = Emote.Heart;
        After(1800, () => { if (Emote == Emote.Heart) Emote = Emote.None; });
        OnPetted?.Invoke();
    }

    /// Drops an apple from above; the dinosaur munches it.
    public void Feed()
    {
        if (Mode is Mode.Egg or Mode.Hatching or Mode.Eat) return;
        lastInteraction = DateTime.Now;
        facingRight = true;
        vx = vy = 0;
        py = RestY();
        SetMode(Mode.Eat);
    }

    // MARK: Interaction

    public void Clicked()
    {
        lastInteraction = DateTime.Now;
        switch (Mode)
        {
            case Mode.Egg:
                crack++;
                eggTimer = 0;
                wobbleUntil = clock + 0.5;
                if (crack >= 4) { SetMode(Mode.Hatching); Sfx.Play("hero"); }
                break;
            case Mode.Hatching: case Mode.Eat: break;
            case Mode.Sleep:
                SetMode(Mode.Idle);
                Say("하암… 깼어!", 2);
                OnPetClick?.Invoke();
                break;
            default:
                if (Mode != Mode.Air) Jump(160);
                OnPetClick?.Invoke();
                break;
        }
    }

    public void Jump(double v)
    {
        if (Mode != Mode.Air) restY = py;   // desktop rule: land back where it jumped from
        hopsLeft = 0;
        vy = v * S / 4; vx = 0; SetMode(Mode.Air);
    }
    public void Wake() { if (Mode == Mode.Sleep) SetMode(Mode.Idle); lastInteraction = DateTime.Now; }
    public void ForceSleep() { if (Mode is Mode.Idle or Mode.Walk or Mode.Look or Mode.Spin) { chasing = false; speedMul = 1; SetMode(Mode.Sleep); } }

    public void ResetToEgg()
    {
        crack = 0; eggTimer = 0;
        SetMode(Mode.Egg);
        py = GroundY();
        Say("다시 알이 됐어요… 톡톡 두드려 주세요.", 5);
    }

    public void ComeHere()
    {
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        px = wa.Left + wa.Width / 2.0 - CanvasW * S / 2.0;
        py = wa.Top + wa.Height / 2.0;
        restY = py;
        vx = vy = 0;
        if (Mode is not (Mode.Egg or Mode.Hatching)) SetMode(Mode.Air);
    }

    void SetMode(Mode m)
    {
        Mode = m;
        modeTime = 0;
        if (m == Mode.Idle) idleFor = Activity switch { 0 => 3 + rng.NextDouble() * 4, 2 => 0.4 + rng.NextDouble(), _ => 1 + rng.NextDouble() * 2 };
    }

    // MARK: Mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            var menu = MenuProvider?.Invoke();
            if (menu != null) Native.ShowMenu(menu, Cursor.Position);   // closes on a click outside, too
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        mouseDown = true; dragging = false;
        downScreen = Cursor.Position; downX = px; downY = py;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = Cursor.Position;
        if (mouseDown)
        {
            int dx = p.X - downScreen.X, dy = p.Y - downScreen.Y;
            if (!dragging && Math.Sqrt(dx * dx + dy * dy) > 4 && Mode != Mode.Hatching)
            {
                dragging = true; lastInteraction = DateTime.Now;
                if (Mode == Mode.Egg) eggHeld = true; else SetMode(Mode.Drag);
            }
            if (dragging && (Mode == Mode.Drag || eggHeld)) { px = downX + dx; py = downY + dy; Render(); OnMoved?.Invoke(); }
            return;
        }
        // moving the mouse back and forth over the dinosaur = petting
        if (lastMove is Point lm) strokeDistance += Math.Sqrt(Math.Pow(p.X - lm.X, 2) + Math.Pow(p.Y - lm.Y, 2));
        lastMove = p;
        if (strokeDistance > 260 * DeviceDpi / 96.0) { strokeDistance = 0; Petted(); }
    }

    protected override void OnMouseLeave(EventArgs e) { lastMove = null; strokeDistance = 0; }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !mouseDown) return;
        mouseDown = false;
        Capture = false;
        if (dragging)
        {
            if (eggHeld) { eggHeld = false; restY = py; }  // the egg is set back down (floor rule: on the floor)
            else if (Mode == Mode.Drag)
            {
                vx = vy = 0;
                restY = py;
                SetMode(Desktop ? Mode.Idle : Mode.Air);   // desktop rule: stays where it was put
            }
        }
        else Clicked();
        dragging = false;
    }

    // MARK: Simulation

    void Tick(double dt)
    {
        clock += dt;
        modeTime += dt;
        int s = S;
        var wa = CurrentScreen().WorkingArea;
        double W = CanvasW * s;

        switch (Mode)
        {
            case Mode.Egg:
                eggTimer += dt;
                if (eggTimer > 12)
                {
                    eggTimer = 0; crack++; wobbleUntil = clock + 0.6;
                    if (crack >= 4) { SetMode(Mode.Hatching); Sfx.Play("hero"); }
                }
                if ((int)(clock * 10) % 40 == 0 && wobbleUntil < clock) wobbleUntil = clock + 0.45;
                break;

            case Mode.Hatching:
                if (modeTime > 3.6)
                {
                    Store.Shared.Update(st => { st.Hatched = true; st.BornAt = DateTime.UtcNow; });
                    SetMode(Mode.Idle);
                    Jump(200);
                    Say($"안녕! 나는 {Store.Shared.State.Name}야 🦖\n나를 눌러서 말 걸어 줘!", 8);
                    OnHatched?.Invoke();
                }
                break;

            case Mode.Eat:
                if (modeTime > 2.8) { SetMode(Mode.Idle); OnAte?.Invoke(); }
                break;

            case Mode.Idle:
                if (DateTime.Now < TalkingUntil) { modeTime = 0; break; }          // pause only while talking
                if ((DateTime.Now - lastInteraction).TotalMinutes > 10 && Emote == Emote.None) { SetMode(Mode.Sleep); break; }
                if (modeTime > idleFor) ChooseActivity(wa, s, W);
                break;

            case Mode.Walk:
            {
                if (DateTime.Now < TalkingUntil) { chasing = false; SetMode(Mode.Idle); break; }
                if (chasing)
                {
                    var c = Cursor.Position;
                    walkTarget = Math.Max(wa.Left - SpriteX * s, Math.Min(c.X - (SpriteX + 12) * s, wa.Right - W + SpriteX * s));
                    if (Desktop) { var (top, bottom) = StandRange(); walkTargetY = Math.Max(top, Math.Min(c.Y - (SpriteY + 22) * s, bottom)); }
                }
                double step = 14 * s * speedMul * dt;
                double dx = walkTarget - px, dy = Desktop ? walkTargetY - py : 0;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist <= step || (chasing && clock > chaseUntil))
                {
                    if (dist <= step) { px = walkTarget; if (Desktop) py = walkTargetY; }
                    restY = py;
                    bool ran = speedMul > 1, chased = chasing;
                    speedMul = 1; chasing = false;
                    if (chased && dist <= step) { Emote = Emote.Heart; After(1500, () => { if (Emote == Emote.Heart) Emote = Emote.None; }); }
                    if (ran && rng.NextDouble() < 0.5) StartHops(1);       // skid to a stop with a little hop
                    else SetMode(Mode.Idle);
                }
                else
                {
                    px += dx / dist * step;
                    if (Desktop) { py += dy / dist * step; restY = py; }
                    if (Math.Abs(dx) > 0.5) facingRight = dx > 0;
                }
                break;
            }

            case Mode.Spin:
                if ((int)(modeTime / 0.15) != (int)((modeTime - dt) / 0.15)) facingRight = !facingRight;
                if (modeTime > 1.2) SetMode(Mode.Idle);
                break;

            case Mode.Look:
                if ((int)(modeTime / 1.1) != (int)((modeTime - dt) / 1.1)) facingRight = !facingRight;
                if (modeTime > 3.3 || DateTime.Now < TalkingUntil) SetMode(Mode.Idle);
                break;

            case Mode.Sleep:
                if (Emote != Emote.None && Emote != Emote.Sleep) SetMode(Mode.Idle);
                break;

            case Mode.Drag:
                break;

            case Mode.Air:
                vy -= 900.0 * s / 4 * dt;
                py -= vy * dt;
                px += vx * dt;
                if (vx != 0) facingRight = vx > 0;
                double minAir = wa.Left - SpriteX * s, maxAir = wa.Right - W + SpriteX * s;
                if ((px <= minAir && vx < 0) || (px >= maxAir && vx > 0)) vx = -vx * 0.8;   // bounce off the screen edge
                double ground = RestY();
                if (vy <= 0 && py >= ground)
                {
                    py = ground;
                    if (hopsLeft > 0) { hopsLeft--; vy = 120.0 * s / 4; break; }   // boing, boing
                    vx = 0;
                    if (vy < -260.0 * s / 4) vy = -vy * 0.3;      // bounce
                    else { vy = 0; SetMode(Mode.Idle); }
                }
                break;
        }

        // keep on screen
        double minPx = wa.Left - SpriteX * s, maxPx = wa.Right - W + SpriteX * s;
        bool held = Mode == Mode.Drag || eggHeld;
        if (!held) px = Math.Max(minPx, Math.Min(px, maxPx));
        if (!held && Mode != Mode.Air) py = RestY();
        if (!held && py < wa.Top - SpriteY * s) { py = wa.Top - SpriteY * s; if (vy > 0) vy = 0; }

        Render();
        if (Bubble.Visible) Bubble.Follow(SpriteRect);
        OnMoved?.Invoke();
    }

    // MARK: Play

    /// "calm" | "normal" | "lively": how long the pet rests and how often it runs and jumps.
    static int Activity => Store.Shared.State.Activity switch { "calm" => 0, "lively" => 2, _ => 1 };

    void ChooseActivity(Rectangle wa, int s, double W)
    {
        if (Store.Shared.State.StayPut)            // stays put: only looks around where it is
        {
            if (rng.NextDouble() < 0.25) SetMode(Mode.Look);
            else { if (rng.NextDouble() < 0.3) facingRight = !facingRight; SetMode(Mode.Idle); }
            return;
        }
        int a = Activity;
        // weights:            walk run hop big spin look chase rest
        int[][] table =
        {
            new[] { 30,  3,  4,  2,  3, 25,  2, 31 },   // calm
            new[] { 30, 15, 12,  8,  8, 12,  6,  9 },   // normal
            new[] { 24, 22, 16, 12, 10,  6,  9,  1 },   // lively
        };
        var w = table[a];
        int roll = rng.Next(w.Sum()), pick = 0;
        while (roll >= w[pick]) { roll -= w[pick]; pick++; }
        switch (pick)
        {
            case 0: WalkTo(wa, s, W, far: false, run: false); break;
            case 1: WalkTo(wa, s, W, far: true, run: true); break;
            case 2: facingRight = rng.Next(2) == 0; StartHops(2 + rng.Next(3)); break;
            case 3: restY = py; vy = 270.0 * s / 4; vx = (facingRight ? 1 : -1) * (40 + rng.Next(50)) * s / 4.0; SetMode(Mode.Air); break;
            case 4: SetMode(Mode.Spin); break;
            case 5: SetMode(Mode.Look); break;
            case 6: chasing = true; chaseUntil = clock + 5; speedMul = 1.6; SetMode(Mode.Walk); break;
            default: if (rng.NextDouble() < 0.3) facingRight = !facingRight; SetMode(Mode.Idle); break;
        }
    }

    void WalkTo(Rectangle wa, int s, double W, bool far, bool run)
    {
        double minX = wa.Left - SpriteX * s, maxX = wa.Right - W + SpriteX * s;
        var (top, bottom) = StandRange();
        double minY = top, maxY = bottom;
        if (Leash is PointF c)                      // chat open: play near it
        {
            minX = Math.Max(minX, c.X - 300); maxX = Math.Min(maxX, c.X + 300);
            minY = Math.Max(minY, c.Y - 300); maxY = Math.Min(maxY, c.Y + 300);
            if (minX > maxX) (minX, maxX) = (maxX, minX);
            if (minY > maxY) (minY, maxY) = (maxY, minY);
        }
        walkTarget = minX + rng.NextDouble() * (maxX - minX);
        if (far && Math.Abs(walkTarget - px) < (maxX - minX) / 3)           // runs go somewhere far
            walkTarget = px - minX > maxX - px ? minX + rng.NextDouble() * (maxX - minX) / 4 : maxX - rng.NextDouble() * (maxX - minX) / 4;
        walkTargetY = Desktop ? minY + rng.NextDouble() * Math.Max(0, maxY - minY) : py;
        speedMul = run ? 2.6 : 1;
        facingRight = walkTarget > px;
        SetMode(Mode.Walk);
    }

    void StartHops(int n)
    {
        restY = py;
        hopsLeft = Math.Max(0, n - 1);
        vy = 120.0 * S / 4;
        vx = (facingRight ? 1 : -1) * 35.0 * S / 4;
        SetMode(Mode.Air);
    }

    Point lastOrigin;
    void Render()
    {
        if (!IsHandleCreated) return;
        using var bmp = Sprite.RenderLayers(Layers(), CanvasW, CanvasH, S);
        var origin = new Point((int)Math.Round(px), (int)Math.Round(py));
        Native.SetLayered(Handle, bmp, origin);
        lastOrigin = origin;
    }

    // MARK: Rendering

    int StageLevel => Companion.Current.Level;

    List<Layer> Layers()
    {
        var o = new List<Layer>();
        double t = clock;
        switch (Mode)
        {
            case Mode.Egg:
            {
                double wob = clock < wobbleUntil ? ((int)(t * 14) % 2 == 0 ? -1 : 1) : 0;
                o.Add(new Layer(Sprites.CrackedEgg(crack), SpriteX + wob, SpriteY));
                break;
            }
            case Mode.Hatching:
            {
                double m = modeTime;
                if (m < 1.0)
                {
                    double wob = (int)(t * 22) % 2 == 0 ? -1 : 1;
                    o.Add(new Layer(Sprites.CrackedEgg(3), SpriteX + wob, SpriteY));
                }
                else if (m < 1.25)
                {
                    o.Add(new Layer(Sprites.CrackedEgg(3), SpriteX, SpriteY));
                    o.AddRange(Sparkles(m - 1.0));
                }
                else if (m < 2.9)
                {
                    double k = (m - 1.25) / 1.65;
                    o.Add(new Layer((int)(m * 3) % 4 == 0 ? Look.Blink : Look.Base, SpriteX, SpriteY + 3));
                    o.Add(new Layer(Sprites.EggBottom, SpriteX, SpriteY));
                    o.Add(new Layer(Sprites.EggTop, SpriteX - k * 9, SpriteY - k * 14, false, Math.Max(0, 1 - k * 1.1)));
                    if (m < 1.6) o.AddRange(Sparkles(m - 1.0));
                }
                else
                {
                    double k = Math.Min(1, (m - 2.9) / 0.6);
                    o.Add(new Layer(Look.Happy, SpriteX, SpriteY + 3 * (1 - k)));
                    o.Add(new Layer(Sprites.EggBottomLeft, SpriteX - k * 6, SpriteY + k * 2, false, 1 - k));
                    o.Add(new Layer(Sprites.EggBottomRight, SpriteX + k * 6, SpriteY + k * 2, false, 1 - k));
                }
                return o;
            }
            case Mode.Eat:
            {
                double m = modeTime;
                double mouthX = SpriteX + 19, mouthY = SpriteY + 6;
                if (m < 0.7)
                {
                    double k = m / 0.7;
                    o.Add(new Layer(Look.Dressed(Look.Talk, StageLevel), SpriteX, SpriteY));
                    o.Add(new Layer(Sprites.Apple, mouthX, -9 + (mouthY + 9) * k));
                }
                else
                {
                    bool chew = (int)(m * 6) % 2 == 0;
                    var b = chew ? Look.Talk : Look.Happy;
                    o.Add(new Layer(Look.Dressed(b, StageLevel), SpriteX, SpriteY + (chew ? 0 : 1)));
                    double eaten = Math.Min(1, (m - 0.7) / 1.6);
                    int rows = (int)(Sprites.Apple.H * eaten);
                    var left = Sprites.Apple.Filtered((x, _) => x >= rows);
                    if (eaten < 1) o.Add(new Layer(left, mouthX, mouthY));
                    if (m > 2.3) o.Add(new Layer(Sprites.Heart, SpriteX + 18, 0 - (m - 2.3) * 4));
                }
                return o;
            }
            default:
                o.Add(new Layer(Look.Dressed(DinoFrame(), StageLevel), SpriteX, SpriteY + Bob(), !facingRight));
                break;
        }
        o.AddRange(EmoteLayers());
        if (clock < celebrateUntil) o.AddRange(Sparkles(1.0 - (celebrateUntil - clock) / 1.6 * 0.8));
        return o;
    }

    Grid DinoFrame()
    {
        double t = clock;
        switch (Mode)
        {
            case Mode.Sleep: return Look.Sleep;
            case Mode.Walk: return (int)(t * 6) % 2 == 0 ? Look.Walk : Look.Base;
            case Mode.Air: case Mode.Drag: case Mode.Spin: return Look.Happy;
            case Mode.Look: return t % 1.1 < 0.12 ? Look.Blink : Look.Base;
            default:
                if (DateTime.Now < TalkingUntil) return (int)(t * 6) % 2 == 0 ? Look.Talk : Look.Base;
                if (Emote == Emote.Heart) return Look.Happy;
                return t % 3.7 < 0.15 ? Look.Blink : Look.Base;
        }
    }

    double Bob() => Mode switch
    {
        Mode.Idle => (int)(clock * 2) % 2 == 0 ? 0 : 1,
        Mode.Walk => (int)(clock * 6) % 2 == 0 ? 0 : -1,
        Mode.Sleep => (int)(clock * 1.2) % 2 == 0 ? 0 : 1,
        Mode.Look => 1,
        Mode.Spin => (int)(clock * 8) % 2 == 0 ? 0 : -1,
        _ => 0,
    };

    IEnumerable<Layer> EmoteLayers()
    {
        double ex = facingRight ? 24.0 : 2.0;
        var e = Mode == Mode.Sleep ? Emote.Sleep : Emote;
        switch (e)
        {
            case Emote.Sleep:
                double p = clock % 2.0 / 2.0;
                return new[]
                {
                    new Layer(Sprites.Z, ex, 5 - p * 4, false, 1 - p * 0.6),
                    new Layer(Sprites.ZSmall, ex - (facingRight ? 3 : -4), 8 - p * 2, false, 0.8),
                };
            case Emote.Think:
                int n = (int)(clock * 3) % 4;
                return Enumerable.Range(0, n).Select(i => new Layer(Sprites.Dot, ex - 4 + i * 4, 2)).ToArray();
            case Emote.Bang:
                return new[] { new Layer(Sprites.Bang, ex + 1, (int)(clock * 4) % 2 == 0 ? 0 : 1) };
            case Emote.Heart:
                return new[] { new Layer(Sprites.Heart, ex - 1, 1 - clock % 1 * 2) };
            default:
                return Array.Empty<Layer>();
        }
    }

    IEnumerable<Layer> Sparkles(double phase)
    {
        double r = 4 + phase * 30;
        var pts = new[] { (-1.0, -0.6), (1.0, -0.8), (-1.1, 0.5), (1.1, 0.4), (0.0, -1.2) };
        return pts.Select(q => new Layer(Sprites.Sparkle, SpriteX + 10 + q.Item1 * r, SpriteY + 10 + q.Item2 * r, false, Math.Max(0, 1 - phase * 1.2)));
    }
}
