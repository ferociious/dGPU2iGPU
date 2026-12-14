namespace dGPU2iGPU.App;

/// <summary>Borderless confirmation popup in the top-right of the primary screen.</summary>
public sealed class ToastForm : Form
{
    private readonly Font _font = new("Segoe UI", 10F);
    private readonly System.Windows.Forms.Timer _timer;

    public ToastForm(string text, TimeSpan duration)
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = GlassTheme.WindowBg;
        ForeColor = GlassTheme.TextPrimary;
        Padding = new Padding(16);
        Opacity = 0.94;
        GlassTheme.ApplyWindowChrome(this, translucent: false);

        var label = new Label
        {
            Text = text,
            ForeColor = Color.White,
            Font = _font,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        label.Click += (_, _) => Close();
        Controls.Add(label);
        Click += (_, _) => Close();

        var measured = TextRenderer.MeasureText(
            text, _font, new Size(420, int.MaxValue), TextFormatFlags.WordBreak);
        Width = Math.Clamp(measured.Width + 32, 220, 452);
        Height = measured.Height + 28;

        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
        Location = new Point(area.Right - Width - 16, area.Top + 16);

        _timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, (int)duration.TotalMilliseconds) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Close();
        };
        Shown += (_, _) => _timer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _font.Dispose();
        }

        base.Dispose(disposing);
    }
}
