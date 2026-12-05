using System.Drawing;
using System.Drawing.Drawing2D;

namespace DinoPet;

/// Small speech bubble that floats above the pet (click-through).
public sealed class BubbleForm : Form
{
    readonly Label label = new();
    readonly System.Windows.Forms.Timer hideTimer = new();
    static readonly Color Ink = Color.FromArgb(0x1B, 0x3A, 0x1F);

    public BubbleForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.White;
        AutoScaleMode = AutoScaleMode.Dpi;
        label.AutoSize = true;
        label.MaximumSize = new Size(LogicalToDeviceUnits(230), 0);
        label.Font = new Font("Malgun Gothic", 10f, FontStyle.Bold);
        label.ForeColor = Color.FromArgb(0x1B, 0x2B, 0x1B);
        label.Location = new Point(LogicalToDeviceUnits(10), LogicalToDeviceUnits(7));
        label.BackColor = Color.Transparent;
        Controls.Add(label);
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED;
            return cp;
        }
    }

    public void ShowText(string text, Rectangle anchor, double seconds = 4)
    {
        label.Text = text;
        var pref = label.GetPreferredSize(new Size(LogicalToDeviceUnits(230), 0));
        int pad = LogicalToDeviceUnits(10);
        Size = new Size(pref.Width + pad * 2, pref.Height + LogicalToDeviceUnits(14));
        Opacity = 0.97;   // makes the layered + transparent window click-through
        using (var path = Rounded(new Rectangle(Point.Empty, Size), LogicalToDeviceUnits(10))) Region = new Region(path);
        Follow(anchor);
        if (!Visible) Show();
        Invalidate();
        hideTimer.Stop();
        hideTimer.Interval = (int)(seconds * 1000);
        hideTimer.Start();
    }

    public void Follow(Rectangle anchor)
    {
        var wa = Screen.FromRectangle(anchor).WorkingArea;
        int x = anchor.Left + anchor.Width / 2 - Width / 2;
        x = Math.Max(wa.Left + 4, Math.Min(x, wa.Right - Width - 4));
        int y = Math.Max(wa.Top + 4, anchor.Top - Height + LogicalToDeviceUnits(4));
        Location = new Point(x, y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int r = LogicalToDeviceUnits(10);
        using var path = Rounded(new Rectangle(1, 1, Width - 3, Height - 3), r);
        using var pen = new Pen(Ink, LogicalToDeviceUnits(2));
        e.Graphics.DrawPath(pen, path);
    }

    static GraphicsPath Rounded(Rectangle rc, int r)
    {
        var p = new GraphicsPath();
        int d = r * 2;
        p.AddArc(rc.Left, rc.Top, d, d, 180, 90);
        p.AddArc(rc.Right - d, rc.Top, d, d, 270, 90);
        p.AddArc(rc.Right - d, rc.Bottom - d, d, d, 0, 90);
        p.AddArc(rc.Left, rc.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
