using System.Drawing;
using System.Runtime.InteropServices;

namespace DinoPet;

static class Native
{
    [DllImport("kernel32.dll")] public static extern bool AttachConsole(int pid);   // print to the cmd window that started us
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

    /// Pop up a right-click menu from a window that never takes focus (the pet, friend dinos).
    /// Windows only closes a menu on an outside click when its app is in the foreground, and these
    /// windows are WS_EX_NOACTIVATE, so: bring the menu itself to the foreground, and as a backstop
    /// close it when a mouse button goes down anywhere outside it.
    public static void ShowMenu(System.Windows.Forms.ContextMenuStrip menu, Point at)
    {
        menu.Show(at);
        SetForegroundWindow(menu.Handle);
        var watch = new System.Windows.Forms.Timer { Interval = 50 };
        bool wasDown = System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None;
        watch.Tick += (_, _) =>
        {
            if (!menu.Visible || menu.IsDisposed) { watch.Stop(); watch.Dispose(); return; }
            bool down = System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None;
            if (down && !wasDown && !OverMenu(menu, System.Windows.Forms.Cursor.Position)) { menu.Close(System.Windows.Forms.ToolStripDropDownCloseReason.AppClicked); }
            wasDown = down;
        };
        watch.Start();
    }

    /// The menu or one of its open submenus is under the point.
    public static bool OverMenu(System.Windows.Forms.ToolStripDropDown d, Point p)
    {
        if (d.Visible && d.Bounds.Contains(p)) return true;
        foreach (System.Windows.Forms.ToolStripItem it in d.Items)
            if (it is System.Windows.Forms.ToolStripDropDownItem di && di.DropDown.Visible && OverMenu(di.DropDown, p)) return true;
        return false;
    }
    public const int WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000,
                     WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

    /// Shows a per-pixel-alpha bitmap as the window's whole content at `pos` (screen pixels).
    public static void SetLayered(IntPtr hwnd, Bitmap bmp, Point pos)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(mem, hbmp);
            var size = new SIZE { Cx = bmp.Width, Cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { X = pos.X, Y = pos.Y };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            if (hbmp != IntPtr.Zero) { SelectObject(mem, old); DeleteObject(hbmp); }
            DeleteDC(mem);
        }
    }

    [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    /// Win+H opens Windows voice typing in the focused text box.
    public static void VoiceTyping()
    {
        const byte VK_LWIN = 0x5B, VK_H = 0x48; const uint UP = 2;
        keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event(VK_H, 0, 0, UIntPtr.Zero);
        keybd_event(VK_H, 0, UP, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, UP, UIntPtr.Zero);
    }
}
