using System.Drawing;

namespace DinoPet;

/// The chat window that opens when the dinosaur is clicked.
public sealed class ChatForm : Form
{
    public enum Role { Me, Dino, Tool, Error, System }

    public Action<string> OnSend;
    public Action OnStop, OnNewChat, OnChatClosed;
    public Action<bool, bool> OnApproval;     // allow, always
    public Action<int> OnChip;
    public Action<int> OnChoice;              // 0 = apply, 1 = cancel, 2 = again
    public Action<byte[]> OnImage;            // an image dropped or pasted for "외형 바꾸기"
    bool choiceMode;
    readonly Label status = new();
    readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 450 };
    readonly ToolTip statusTip = new();
    string statusText; int statusDots;
    Button allowBtn, alwaysBtn, denyBtn;

    public static readonly string[] Chips = { "📖 이야기", "❓ 퀴즈", "🔤 끝말잇기", "🍎 밥 주기" };

    readonly Label header = new();
    readonly RichTextBox log = new();
    readonly TextBox input = new();
    readonly Button send = new(), mic = new(), newChat = new();
    readonly Panel approval = new();
    readonly Label approvalLabel = new();
    bool busy;

    static readonly Color Bg = Color.FromArgb(0x1F, 0x26, 0x3A), Panel2 = Color.FromArgb(0x2A, 0x33, 0x4D),
        Green = Color.FromArgb(0x3F, 0x8F, 0x35), Chip = Color.FromArgb(0x34, 0x45, 0x6B), Purple = Color.FromArgb(0x6B, 0x3F, 0xA0),
        Red = Color.FromArgb(0xB0, 0x3A, 0x3A);

    public ChatForm()
    {
        Text = "DinoPet";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(380, 500);
        BackColor = Bg;
        Font = new Font("Malgun Gothic", 10f);
        Icon = Sprite.DinoIcon(32);

        // transcript (fills)
        log.ReadOnly = true;
        log.BorderStyle = BorderStyle.None;
        log.BackColor = Bg;
        log.ForeColor = Color.White;
        log.Dock = DockStyle.Fill;
        log.Font = new Font("Malgun Gothic", 10.5f);
        log.DetectUrls = false;
        var logWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 6, 6), BackColor = Bg };
        logWrap.Controls.Add(log);
        Controls.Add(logWrap);

        // header (top)
        var top = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = Panel2, Padding = new Padding(10, 8, 8, 8) };
        header.Dock = DockStyle.Fill;
        header.ForeColor = Color.White;
        header.Font = new Font("Malgun Gothic", 11f, FontStyle.Bold);
        header.TextAlign = ContentAlignment.MiddleLeft;
        Style(newChat, "새 대화", Chip);
        newChat.Dock = DockStyle.Right; newChat.Width = 70;
        newChat.Click += (_, _) => OnNewChat?.Invoke();
        top.Controls.Add(header);
        top.Controls.Add(newChat);
        Controls.Add(top);

        // approval card (bottom, hidden)
        approval.Dock = DockStyle.Bottom;
        approval.Height = 118;
        approval.BackColor = Color.FromArgb(0x4A, 0x3B, 0x1E);
        approval.Padding = new Padding(10, 6, 10, 6);
        approval.Visible = false;
        // the text scrolls when it is taller than the space the card may take; buttons grow with their text and wrap
        labelHost.Dock = DockStyle.Fill;
        labelHost.AutoScroll = true;
        labelHost.BackColor = Color.Transparent;
        approvalLabel.AutoSize = true;
        approvalLabel.ForeColor = Color.White;
        approvalLabel.Location = new Point(0, 0);
        labelHost.Controls.Add(approvalLabel);
        approveRow.Dock = DockStyle.Bottom;
        approveRow.AutoSize = true;
        approveRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        approveRow.WrapContents = true;
        approveRow.FlowDirection = FlowDirection.LeftToRight;
        approveRow.BackColor = Color.Transparent;
        approveRow.Padding = new Padding(0, 4, 0, 0);
        var allow = allowBtn = new Button(); Style(allow, "허용", Green);
        var always = alwaysBtn = new Button(); Style(always, "이 대화에서 항상", Chip);
        var deny = denyBtn = new Button(); Style(deny, "거부", Red);
        foreach (var b in new[] { allow, always, deny })
        {
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.MinimumSize = new Size(Px(70), Px(30));
            b.Padding = new Padding(Px(8), Px(2), Px(8), Px(2));
            b.TextChanged += (_, _) => LayoutCard();
        }
        allow.Click += (_, _) => Choose(0, () => OnApproval?.Invoke(true, false));
        always.Click += (_, _) => Choose(2, () => OnApproval?.Invoke(true, true));
        deny.Click += (_, _) => Choose(1, () => OnApproval?.Invoke(false, false));
        approveRow.Controls.AddRange(new Control[] { allow, always, deny, linkBtn });
        linkBtn.AutoSize = true;
        linkBtn.Visible = false;
        linkBtn.LinkColor = Color.FromArgb(0x9C, 0xC8, 0xFF);
        linkBtn.ActiveLinkColor = Color.White;
        linkBtn.Margin = new Padding(Px(4), Px(6), 0, Px(2));
        linkBtn.LinkClicked += (_, _) => Choose(3, () => { });
        approveRow.SetFlowBreak(deny, true);
        approval.Controls.Add(labelHost);
        approval.Controls.Add(approveRow);
        Resize += (_, _) => LayoutCard();
        approvalLabel.TextChanged += (_, _) => LayoutCard();
        approval.VisibleChanged += (_, _) => LayoutCard();
        Controls.Add(approval);

        // one-line status ("🦖 디노 작업 중… · 살펴보는 중") — tool steps never go into the transcript
        status.Dock = DockStyle.Bottom;
        status.Height = 22;
        status.Padding = new Padding(12, 2, 8, 0);
        status.ForeColor = Color.FromArgb(0xC8, 0xE6, 0xA0);
        status.BackColor = Bg;
        status.Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
        status.AutoEllipsis = true;
        status.Visible = false;
        statusTimer.Tick += (_, _) => { statusDots = (statusDots + 1) % 4; RenderStatus(); };
        Controls.Add(status);

        // chips (bottom)
        var chips = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 40, ColumnCount = 4, Padding = new Padding(8, 4, 8, 2), BackColor = Bg };
        for (int i = 0; i < 4; i++) chips.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        for (int i = 0; i < Chips.Length; i++)
        {
            var b = new Button(); Style(b, Chips[i], Chip);
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(2);
            int idx = i;
            b.Click += (_, _) => OnChip?.Invoke(idx);
            chips.Controls.Add(b, i, 0);
        }
        Controls.Add(chips);

        // input row (bottom-most)
        var row = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(10, 6, 10, 8), BackColor = Bg };
        input.Dock = DockStyle.Fill;
        input.Font = new Font("Malgun Gothic", 11f);
        input.PlaceholderText = "말 걸기… 🎤 누르면 말로 해도 돼";
        input.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; SendTapped(); }
            if (e.KeyCode == Keys.V && e.Control && Clipboard.ContainsImage())   // paste a picture → 외형 바꾸기
            {
                e.SuppressKeyPress = true;
                using var img = Clipboard.GetImage();
                if (img != null) OnImage?.Invoke(Designer.PngData(img));
            }
        };
        Style(mic, "🎤", Purple); mic.Dock = DockStyle.Right; mic.Width = 40;
        mic.Click += (_, _) => { input.Focus(); Native.VoiceTyping(); };
        new ToolTip().SetToolTip(mic, "말로 하기 (Windows 음성 입력, Win+H)");
        Style(send, "보내기", Green); send.Dock = DockStyle.Right; send.Width = 70;
        send.Click += (_, _) => SendTapped();
        row.Controls.Add(input);
        row.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6, BackColor = Bg });
        row.Controls.Add(mic);
        row.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6, BackColor = Bg });
        row.Controls.Add(send);
        Controls.Add(row);

        // drop an image file anywhere on the chat → 외형 바꾸기
        EnableDrop(this);
        RefreshHeader();
    }

    void EnableDrop(Control c)
    {
        c.AllowDrop = true;
        c.DragEnter += (_, e) => e.Effect = ImageFrom(e.Data, peek: true) ? DragDropEffects.Copy : DragDropEffects.None;
        c.DragDrop += (_, e) => { if (DroppedImage(e.Data) is byte[] png) OnImage?.Invoke(png); };
        foreach (Control child in c.Controls) EnableDrop(child);
    }

    static bool ImageFrom(IDataObject d, bool peek) =>
        d.GetDataPresent(DataFormats.Bitmap) ||
        (d.GetData(DataFormats.FileDrop) is string[] files && files.Any(f => Designer.ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())));

    static byte[] DroppedImage(IDataObject d)
    {
        if (d.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files)
                if (Designer.ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())) return Designer.PngDataFromFile(f);
        if (d.GetData(DataFormats.Bitmap) is Image img) return Designer.PngData(img);
        return null;
    }

    void Choose(int i, Action approval)
    {
        bool wasChoice = choiceMode;
        HideApproval();
        if (wasChoice) OnChoice?.Invoke(i); else approval();
    }

    /// "이 모습으로 바꿀까?" [적용] [다시 그려 줘] [취소]
    public void ShowChoice(string text)
    {
        choiceMode = true;
        approvalLabel.Text = text;
        cardTip.SetToolTip(approvalLabel, "");
        alwaysBtn.Visible = true;
        linkBtn.Visible = false;
        allowBtn.Text = "적용"; alwaysBtn.Text = "다시 그려 줘"; denyBtn.Text = "취소";
        approval.Visible = true;
    }

    readonly ToolTip cardTip = new();
    readonly Panel labelHost = new();
    readonly FlowLayoutPanel approveRow = new();

    int Px(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    /// Card height = measured text + wrapped button rows + padding, at most 60% of the window.
    void LayoutCard()
    {
        if (approval == null || !approval.Visible) return;
        int inner = Math.Max(Px(120), approval.ClientSize.Width - approval.Padding.Horizontal);
        approvalLabel.MaximumSize = new Size(inner - SystemInformation.VerticalScrollBarWidth, 0);
        var text = TextRenderer.MeasureText(approvalLabel.Text + " ", approvalLabel.Font,
            new Size(inner - SystemInformation.VerticalScrollBarWidth, 0), TextFormatFlags.WordBreak);
        int rows = approveRow.GetPreferredSize(new Size(inner, 0)).Height;
        int want = text.Height + rows + approval.Padding.Vertical + Px(6);
        approval.Height = Math.Min(want, (int)(ClientSize.Height * 0.6));
    }

    /// AI connection card: [primary] [나중에] [다시 확인]. `details` (commands, error text) only as a tooltip.
    public void ShowConnect(string text, string primary, string details) => ShowCard(text, primary, "나중에", "다시 확인", details, "다른 AI를 쓰고 있다면?");
    readonly LinkLabel linkBtn = new();

    /// A 2–3 button choice card (index 0, 1, 2 → OnChoice). `details` only as a tooltip.
    public void ShowCard(string text, string b0, string b1, string b2, string details = null, string link = null)
    {
        choiceMode = true;
        linkBtn.Text = link ?? "";
        linkBtn.Visible = link != null;
        approvalLabel.Text = text + (details == null ? "" : "\nⓘ 자세히 보기: 여기에 마우스를 올려 봐");
        cardTip.SetToolTip(approvalLabel, details ?? "");
        allowBtn.Text = b0; denyBtn.Text = b1; alwaysBtn.Text = b2 ?? "";
        alwaysBtn.Visible = b2 != null;
        approval.Visible = true;
        LayoutCard();
    }

    // test hooks (DINOPET_DEMO)
    public string DemoText => log.Text + (approval.Visible ? "\n[카드] " + approvalLabel.Text + " | " + allowBtn.Text + " / " + denyBtn.Text + " / " + alwaysBtn.Text + (linkBtn.Visible ? " / (링크) " + linkBtn.Text : "") : "");
    public void DemoChoose(int i) { if (i == 3) Choose(3, () => { }); else (i == 0 ? allowBtn : i == 1 ? denyBtn : alwaysBtn).PerformClick(); }

    static void Style(Button b, string text, Color c)
    {
        b.Text = text;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.BackColor = c;
        b.ForeColor = Color.White;
        b.Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
        b.Cursor = Cursors.Hand;
        b.UseVisualStyleBackColor = false;
    }

    public bool IsOpen => Visible;
    public bool IsEmpty => log.TextLength == 0;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            OnChatClosed?.Invoke();
        }
        base.OnFormClosing(e);
    }

    public void OpenNear(Rectangle sprite)
    {
        Position(sprite);
        if (!Visible) Show();
        Activate();
        input.Focus();
    }

    public void Position(Rectangle sprite)
    {
        var wa = Screen.FromRectangle(sprite).WorkingArea;
        int x = sprite.Right + 8;
        if (x + Width > wa.Right) x = sprite.Left - Width - 8;
        x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
        int y = Math.Max(wa.Top, Math.Min(sprite.Bottom - Height, wa.Bottom - Height));
        Location = new Point(x, y);
    }

    public void CloseChat() { Hide(); OnChatClosed?.Invoke(); }

    public void RefreshHeader()
    {
        var s = Store.Shared.State;
        header.Text = $"🦖 {s.Name} · {Companion.Current.Name} {Companion.HeartsText}";
        Text = s.KidMode ? $"{s.Name}와 이야기" : $"{s.Name} · 컴퓨터 조작 켜짐";
    }

    void SendTapped()
    {
        if (busy) { OnStop?.Invoke(); return; }
        string t = input.Text.Trim();
        if (t.Length == 0) return;
        input.Clear();
        Append(Role.Me, t);
        OnSend?.Invoke(t);
    }

    public void SetBusy(bool b)
    {
        busy = b;
        send.Text = b ? "멈추기" : "보내기";
        send.BackColor = b ? Red : Green;
    }

    public void Append(Role role, string text)
    {
        var s = Store.Shared.State;
        (string who, Color c) = role switch
        {
            Role.Me => ($"{Companion.Friend}: ", Color.FromArgb(0x9C, 0xC8, 0xFF)),
            Role.Dino => ($"{s.Name}: ", Color.FromArgb(0xB6, 0xEA, 0x8F)),
            Role.Tool => ("🔧 ", Color.FromArgb(0xC9, 0xB3, 0xFF)),
            Role.Error => ("⚠️ ", Color.FromArgb(0xFF, 0x8A, 0x8A)),
            _ => ("", Color.FromArgb(0xB0, 0xB8, 0xC8)),
        };
        if (log.TextLength > 0) log.AppendText("\n");
        log.SelectionStart = log.TextLength;
        log.SelectionLength = 0;
        log.SelectionColor = c;
        log.SelectionFont = new Font(log.Font, FontStyle.Bold);
        log.AppendText(who);
        log.SelectionColor = role is Role.Me or Role.Dino ? Color.White : c;
        log.SelectionFont = log.Font;
        log.AppendText(text.Trim() + "\n");
        log.SelectionStart = log.TextLength;
        log.ScrollToCaret();
    }

    public void ClearTranscript() => log.Clear();

    public bool CardVisible => approval.Visible;

    /// "OO님 디노: …" with that friend's look as a little icon (falls back to text if the picture can't be embedded).
    public void AppendFriend(Bitmap icon, string name, string text)
    {
        if (log.TextLength > 0) log.AppendText("\n");
        log.SelectionStart = log.TextLength;
        log.SelectionLength = 0;
        try
        {
            using var ms = new MemoryStream();
            icon.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            string hex = Convert.ToHexString(ms.ToArray());
            int goal = 270;    // twips (~18px)
            log.SelectedRtf = $@"{{\rtf1{{\pict\pngblip\picw{icon.Width}\pich{icon.Height}\picwgoal{goal}\pichgoal{goal} {hex}}}}}";
        }
        catch { log.AppendText("🦖"); }
        log.SelectionStart = log.TextLength;
        log.SelectionColor = Color.FromArgb(0xFF, 0xD9, 0x8A);
        log.SelectionFont = new Font(log.Font, FontStyle.Bold);
        log.AppendText($" {name}님 디노: ");
        log.SelectionColor = Color.White;
        log.SelectionFont = log.Font;
        log.AppendText(text.Trim() + "\n");
        log.SelectionStart = log.TextLength;
        log.ScrollToCaret();
    }

    public void ShowApproval(string tool, string summary)
    {
        choiceMode = false;
        cardTip.SetToolTip(approvalLabel, "");
        alwaysBtn.Visible = true;
        linkBtn.Visible = false;
        allowBtn.Text = "허용"; alwaysBtn.Text = "이 대화에서 항상 허용"; denyBtn.Text = "거부";
        approvalLabel.Text = $"{ActionQueue.Friendly(tool)} 해도 될까?\n자세히: {summary}";
        approval.Visible = true;
    }

    public void HideApproval() { approval.Visible = false; choiceMode = false; linkBtn.Visible = false; }

    /// Shows (or with null hides) the one-line status above the chips, with animated dots.
    /// `details` (this turn's steps) appear as a tooltip.
    public void SetStatus(string text, string details = null)
    {
        statusText = text;
        statusTip.SetToolTip(status, details ?? "");
        if (text == null) { statusTimer.Stop(); status.Visible = false; return; }
        status.Visible = true;
        RenderStatus();
        if (!statusTimer.Enabled) statusTimer.Start();
    }

    void RenderStatus()
    {
        if (statusText != null) status.Text = "🦖 디노 작업 중" + new string('.', statusDots + 1) + " · " + statusText;
    }
}
