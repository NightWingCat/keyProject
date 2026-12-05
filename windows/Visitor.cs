namespace DinoPet;

/// A paired friend's dino "visits": walks in from the nearest screen edge, says the message, waves and walks out.
/// Purely visual (click-through); can be turned off in the menu.
public sealed class Visitor : Form
{
    static Visitor current;
    readonly PictureBox pic = new();
    readonly Label bubble = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 33 };
    readonly SharedLook look;
    readonly int startX, stopX, y, size;
    double t;
    static readonly Color Key = Color.FromArgb(255, 0, 255);

    public static void Show(SharedLook look, string name, string text, Rectangle near)
    {
        current?.Finish();
        current = new Visitor(look, name, text, near);
        current.Show();
    }

    Visitor(SharedLook look, string name, string text, Rectangle near)
    {
        this.look = look;
        size = (int)(72 * DeviceDpi / 96.0);
        int w = (int)(240 * DeviceDpi / 96.0), h = size + (int)(70 * DeviceDpi / 96.0);
        var wa = Screen.FromRectangle(near).WorkingArea;
        bool fromLeft = near.X + near.Width / 2 > wa.X + wa.Width / 2;
        y = Math.Min(wa.Bottom - h, near.Bottom - h);
        startX = fromLeft ? wa.Left - w : wa.Right;
        stopX = fromLeft ? Math.Max(wa.Left, near.Left - w + 20) : Math.Min(wa.Right - w, near.Right - 20);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Key;
        TransparencyKey = Key;
        Bounds = new Rectangle(startX, y, w, h);
        bubble.Text = $"{name}님 디노: {(text.Length > 80 ? text[..80] : text)}";
        bubble.BackColor = Color.White;
        bubble.ForeColor = Color.Black;
        bubble.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
        bubble.Bounds = new Rectangle(8, 4, w - 16, h - size - 10);
        bubble.Visible = false;
        pic.SizeMode = PictureBoxSizeMode.StretchImage;
        pic.Bounds = new Rectangle((w - size) / 2, h - size, size, size);
        pic.BackColor = Key;
        Controls.Add(pic); Controls.Add(bubble);
        Render(true, fromLeft);
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    // click-through, no activation
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x20 | 0x80000 | 0x08000000; return cp; }   // TRANSPARENT | LAYERED | NOACTIVATE
    }
    protected override bool ShowWithoutActivation => true;

    void Render(bool walking, bool right)
    {
        var old = pic.Image;
        pic.Image = look.Image(4, walking, !right);
        old?.Dispose();
    }

    void Tick()
    {
        t += 0.033;
        const double walkIn = 2, stay = 5, walkOut = 2;
        bool right = startX < stopX;
        int x;
        if (t < walkIn) { x = startX + (int)((stopX - startX) * t / walkIn); Render((int)(t * 6) % 2 == 0, right); }
        else if (t < walkIn + stay) { x = stopX; bubble.Visible = true; Render(false, right); }
        else if (t < walkIn + stay + walkOut)
        {
            bubble.Visible = false;
            x = stopX + (int)((startX - stopX) * (t - walkIn - stay) / walkOut);
            Render((int)(t * 6) % 2 == 0, !right);
        }
        else { Finish(); return; }
        int hop = t > walkIn && t < walkIn + stay ? (int)(Math.Abs(Math.Sin((t - walkIn) * 3)) * 6) : 0;
        Location = new Point(x, y - hop);
    }

    void Finish()
    {
        timer.Stop();
        if (current == this) current = null;
        Close();
        Dispose();
    }
}
