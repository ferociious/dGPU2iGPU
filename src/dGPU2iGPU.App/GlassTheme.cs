using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace dGPU2iGPU.App;

/// <summary>
/// Original dark frosted-glass theme for dGPU2iGPU on Windows 11:
/// obsidian surfaces, elevated hairline-bordered cards, crisp ice-cyan accents,
/// and native Windows 11 DWM dark title bar + rounded corners + Acrylic backdrop.
/// </summary>
public static class GlassTheme
{
    public static readonly Color WindowBg = Color.FromArgb(17, 18, 22);         // #111216
    public static readonly Color SurfaceBg = Color.FromArgb(26, 28, 35);        // #1A1C23
    public static readonly Color InputBg = Color.FromArgb(20, 22, 28);          // #14161C
    public static readonly Color HoverBg = Color.FromArgb(37, 41, 52);          // #252934
    public static readonly Color BorderColor = Color.FromArgb(46, 51, 64);      // #2E3340
    public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);   // #F1F5F9
    public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);     // #94A3B8
    public static readonly Color Accent = Color.FromArgb(14, 165, 233);         // #0EA5E9 (Ice Cyan)
    public static readonly Color AccentHover = Color.FromArgb(56, 189, 248);    // #38BDF8
    public static readonly Color Success = Color.FromArgb(52, 211, 153);        // #34D399
    public static readonly Color Warning = Color.FromArgb(251, 191, 36);        // #FBBF24
    public static readonly Color Error = Color.FromArgb(248, 113, 113);         // #F87171

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtTransientWindow = 3; // Windows 11 Acrylic glass

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    /// <summary>Applies Windows 11 dark title bar, uniform rounded corners, and Acrylic glass backdrop.</summary>
    public static void ApplyWindowChrome(Form form, bool translucent = true)
    {
        form.BackColor = WindowBg;
        form.ForeColor = TextPrimary;
        if (translucent)
        {
            form.Opacity = 0.96;
        }

        void ApplyDwm()
        {
            if (!form.IsHandleCreated) return;
            try
            {
                var dark = 1;
                DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

                var round = DwmwcpRound;
                DwmSetWindowAttribute(form.Handle, DwmwaWindowCornerPreference, ref round, sizeof(int));

                var backdrop = DwmsbtTransientWindow;
                DwmSetWindowAttribute(form.Handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));

                var borderColorRef = ColorTranslator.ToWin32(BorderColor);
                DwmSetWindowAttribute(form.Handle, DwmwaBorderColor, ref borderColorRef, sizeof(int));
            }
            catch
            {
                // Older Windows builds safely ignore unsupported DWM attributes.
            }
        }

        if (form.IsHandleCreated)
        {
            ApplyDwm();
        }
        else
        {
            form.HandleCreated += (_, _) => ApplyDwm();
        }
    }

    public static void StyleControlTree(Control root, Button? primaryButton = null)
    {
        foreach (Control c in root.Controls)
        {
            switch (c)
            {
                case Button btn:
                    StyleButton(btn, isPrimary: ReferenceEquals(btn, primaryButton));
                    break;
                case TextBox tb:
                    tb.BackColor = InputBg;
                    tb.ForeColor = TextPrimary;
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case ComboBox cb:
                    cb.BackColor = InputBg;
                    cb.ForeColor = TextPrimary;
                    cb.FlatStyle = FlatStyle.Flat;
                    break;
                case NumericUpDown num:
                    num.BackColor = InputBg;
                    num.ForeColor = TextPrimary;
                    num.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case LinkLabel link:
                    link.LinkColor = AccentHover;
                    link.ActiveLinkColor = TextPrimary;
                    link.VisitedLinkColor = AccentHover;
                    link.BackColor = Color.Transparent;
                    break;
                case CheckBox chk:
                    chk.ForeColor = TextPrimary;
                    chk.BackColor = Color.Transparent;
                    break;
                case RadioButton rb:
                    rb.ForeColor = TextPrimary;
                    rb.BackColor = Color.Transparent;
                    break;
                case Label lbl:
                    lbl.BackColor = Color.Transparent;
                    if (lbl.ForeColor == SystemColors.ControlText)
                    {
                        lbl.ForeColor = TextPrimary;
                    }
                    else if (lbl.ForeColor == SystemColors.GrayText)
                    {
                        lbl.ForeColor = TextMuted;
                    }
                    break;
            }

            if (c.HasChildren)
            {
                StyleControlTree(c, primaryButton);
            }
        }
    }

    public static void StyleButton(Button btn, bool isPrimary)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 1;
        btn.Cursor = Cursors.Hand;

        if (isPrimary)
        {
            btn.BackColor = Accent;
            btn.ForeColor = Color.FromArgb(10, 14, 20);
            btn.FlatAppearance.BorderColor = AccentHover;
            btn.FlatAppearance.MouseOverBackColor = AccentHover;
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(2, 132, 199);
        }
        else
        {
            btn.BackColor = SurfaceBg;
            btn.ForeColor = TextPrimary;
            btn.FlatAppearance.BorderColor = BorderColor;
            btn.FlatAppearance.MouseOverBackColor = HoverBg;
            btn.FlatAppearance.MouseDownBackColor = InputBg;
        }
    }

    public static ContextMenuStrip CreateGlassContextMenu()
    {
        var menu = new ContextMenuStrip
        {
            BackColor = WindowBg,
            ForeColor = TextPrimary,
            ShowImageMargin = true,
            Renderer = new ToolStripProfessionalRenderer(new GlassColorTable()),
        };
        return menu;
    }

    private sealed class GlassColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder => BorderColor;
        public override Color MenuItemBorder => BorderColor;
        public override Color MenuItemSelected => HoverBg;
        public override Color MenuItemSelectedGradientBegin => HoverBg;
        public override Color MenuItemSelectedGradientEnd => HoverBg;
        public override Color ToolStripDropDownBackground => WindowBg;
        public override Color ImageMarginGradientBegin => WindowBg;
        public override Color ImageMarginGradientMiddle => WindowBg;
        public override Color ImageMarginGradientEnd => WindowBg;
        public override Color SeparatorDark => BorderColor;
        public override Color SeparatorLight => WindowBg;
        public override Color CheckBackground => Accent;
        public override Color CheckSelectedBackground => AccentHover;
    }
}
