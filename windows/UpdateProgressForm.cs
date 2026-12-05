using System.Drawing;
using System.Windows.Forms;

namespace DinoPet;

/// Small window that shows the update steps with a progress bar (download → SHA256 → swap → restart).
sealed class UpdateProgressForm : Form
{
    readonly Label stepLabel = new() { AutoSize = false, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
    readonly Label pctLabel = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
    readonly ProgressBar bar = new() { Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Continuous };
    readonly Label list = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f) };

    public UpdateProgressForm(string version)
    {
        Text = $"DinoPet 업데이트 — {version}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ControlBox = false;                      // can't be closed half-way
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(400, 200);
        stepLabel.SetBounds(20, 16, 290, 24);
        pctLabel.SetBounds(310, 16, 70, 24);
        bar.SetBounds(20, 46, 360, 22);
        list.SetBounds(20, 82, 360, 106);
        Controls.AddRange(new Control[] { stepLabel, pctLabel, bar, list });
        SetStep(Updater.Step.Download, 0);
    }

    public static string ListText(Updater.Step step)
    {
        var lines = new System.Collections.Generic.List<string>();
        foreach (Updater.Step s in System.Enum.GetValues(typeof(Updater.Step)))
            lines.Add((s < step ? "✅ " : s == step ? "▶ " : "○ ") + $"{(int)s}. " + Updater.StepTitle(s));
        return string.Join("\n", lines);
    }

    public void SetStep(Updater.Step step, double fraction)
    {
        int pct = (int)System.Math.Round(Updater.Overall(step, fraction) * 100);
        bar.Value = System.Math.Clamp(pct, 0, 100);
        pctLabel.Text = pct + "%";
        stepLabel.Text = $"{(int)step}/4 · " + Updater.StepTitle(step) + (step == Updater.Step.Download ? "…" : "");
        list.Text = ListText(step);
    }
}
