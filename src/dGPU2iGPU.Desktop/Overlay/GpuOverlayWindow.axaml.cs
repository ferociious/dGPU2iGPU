using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.Desktop.Overlay;

public partial class GpuOverlayWindow : Window
{
    private const string PausePathData = "M 4,2 L 4,10 M 8,2 L 8,10";
    private const string PlayPathData = "M 3.2,2.2 L 9.5,6 L 3.2,9.8 Z";
    private const string ChevDownData = "M 2.5,4.3 L 6,7.8 L 9.5,4.3";
    private const string ChevUpData = "M 2.5,7.8 L 6,4.3 L 9.5,7.8";
    private double GetBarMaxWidth() => Math.Max(48.0, DGpuTrack.Bounds.Width > 10 ? DGpuTrack.Bounds.Width : 132.0);

    private static readonly IBrush Emerald = Brush.Parse("#34D399");
    private static readonly IBrush Sky = Brush.Parse("#38BDF8");
    private static readonly IBrush Amber = Brush.Parse("#FBBF24");
    private static readonly IBrush Purple = Brush.Parse("#C084FC");
    private static readonly IBrush Rose = Brush.Parse("#FB7185");
    private static readonly IBrush Dim = Brush.Parse("#64748B");
    private static readonly IBrush TextPrimary = Brush.Parse("#F1F5F9");
    private static readonly IBrush TextMuted = Brush.Parse("#94A3B8");

    private readonly GpuTelemetryService _service;
    private readonly OverlayState _state;
    private bool _expanded;
    private bool _locked;
    private bool _compact;
    private bool _autoHideFullscreen;
    private bool _clickThrough;
    private bool _pixelShift;
    private bool _idleDim;
    private bool _monochrome;
    private bool _resizable;
    private GpuMode _activeGpuMode = GpuMode.DGpu;
    private bool _resizing;
    private PixelPoint _resizeStartScreen;
    private double _resizeStartW;
    private double _resizeStartH;
    private bool _isHovered;
    private bool _isIdle = true;
    private bool _hiddenByFullscreen;
    private bool _dragging;
    private PixelPoint _dragStartScreen;
    private PixelPoint _dragStartWin;
    private PixelPoint _anchorPos;
    private DispatcherTimer? _pixelShiftTimer;
    private DispatcherTimer? _warningTimer;
    private int _pixelShiftStep;
    private static readonly (int Dx, int Dy)[] PixelShiftOrbit =
    [
        (0, 0), (2, 0), (4, 0), (4, 2),
        (4, 4), (2, 4), (0, 4), (-2, 4),
        (-4, 4), (-4, 2), (-4, 0), (-4, -2),
        (-4, -4), (-2, -4), (0, -4), (2, -4),
    ];
    private List<QueueItem> _currentQueue = [];
    private readonly Queue<int> _dGpuHistory = new();
    private readonly Queue<int> _dGpuVramHistory = new();
    private readonly Queue<int> _iGpuHistory = new();
    private readonly Queue<int> _iGpuVramHistory = new();
    private readonly Queue<int> _sysRamHistory = new();
    private const int SparklineMaxSamples = 30;
    private GpuTelemetrySnapshot? _lastSnapshot;
    private int _dragQueueIdx = -1;

    public event Action? HiddenByUser;
    public event Action? ToggleDisplayRequested;

    [Obsolete("Designer/XAML loader only.")]
    public GpuOverlayWindow() : this(new GpuTelemetryService()) { }

    public GpuOverlayWindow(GpuTelemetryService service)
    {
        InitializeComponent();
        _service = service;
        _state = OverlayState.Load();

        _locked = _state.Locked;
        _compact = _state.Compact;
        _autoHideFullscreen = _state.AutoHideFullscreen;
        _clickThrough = _state.ClickThrough;
        _pixelShift = _state.PixelShift;
        _idleDim = _state.IdleDim;
        _monochrome = _state.Monochrome;
        _resizable = _state.Resizable;
        ApplyCompactMode();
        ApplyResizableMode(restoreSize: true);
        UpdateMenuLabels();

        ApplyOpacity(_state.Opacity ?? 0.85);
        _service.SnapshotUpdated += OnSnapshot;
        Opened += OnWindowOpened;
        SizeChanged += OnOverlaySizeChanged;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized && !_hiddenByFullscreen)
            {
                WindowState = WindowState.Normal;
            }
        };

        _pixelShiftTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        _pixelShiftTimer.Tick += (_, _) => StepPixelShift();
        if (_pixelShift) _pixelShiftTimer.Start();
    }

    private void ApplyCompactMode()
    {
        MeterGrid.IsVisible = !_compact;
    }

    private void UpdateMenuLabels()
    {
        MenuLockPosition.Header = _locked ? "Unlock Position" : "Lock Position";
        MenuCompactMode.Header = _compact ? "Full Mode (4 bars)" : "Compact Mode";
        MenuAutoHideFullscreen.Header = _autoHideFullscreen ? "✓ Auto-Hide in Fullscreen" : "Auto-Hide in Fullscreen";
        MenuClickThrough.Header = _clickThrough ? "✓ Click-Through Mode" : "Click-Through Mode";
        MenuPixelShift.Header = _pixelShift ? "✓ OLED Pixel Shift" : "OLED Pixel Shift";
        MenuIdleDim.Header = _idleDim ? "✓ Idle Auto-Dim" : "Idle Auto-Dim";
        MenuMonochrome.Header = _monochrome ? "✓ Monochrome (OLED)" : "Monochrome (OLED)";
        MenuResizable.Header = _resizable ? "✓ Resize Window" : "Resize Window";
    }

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);
    private const int DwmwaColorDefault = unchecked((int)0xFFFFFFFF);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static void ApplyWindowsDwmFrame(IntPtr hwnd, bool isTransparent)
    {
        var cornerPref = isTransparent ? DwmwcpDoNotRound : DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

        var borderColor = isTransparent ? DwmwaColorNone : DwmwaColorDefault;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
    }

    private void ApplyPlatformWindowHints()
    {
        var handle = TryGetPlatformHandle();
        if (handle is null || handle.Handle == IntPtr.Zero) return;

        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsDwmFrame(handle.Handle, _isTransparent);
            ApplyWindowsExStyle(handle.Handle, _clickThrough);
        }
        else if (OperatingSystem.IsLinux())
        {
            ApplyLinuxSkipSwitcher(handle.Handle);
        }
    }

    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x80000;
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExAppWindow = 0x40000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private static void ApplyWindowsExStyle(IntPtr hwnd, bool clickThrough)
    {
        var style = GetWindowLong(hwnd, GwlExStyle);
        style = (style | WsExToolWindow) & ~WsExAppWindow;
        if (clickThrough)
            style |= WsExLayered | WsExTransparent;
        else
            style &= ~WsExTransparent;
        _ = SetWindowLong(hwnd, GwlExStyle, style);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XClientMessageEvent
    {
        public int Type;
        public ulong Serial;
        public int SendEvent;
        public IntPtr Display;
        public IntPtr Window;
        public IntPtr MessageType;
        public int Format;
        public IntPtr Data0;
        public IntPtr Data1;
        public IntPtr Data2;
        public IntPtr Data3;
        public IntPtr Data4;
        // Pad to 192 bytes (sizeof(XEvent) on x64)
        private long _pad0, _pad1, _pad2, _pad3, _pad4, _pad5, _pad6, _pad7, _pad8, _pad9, _pad10, _pad11, _pad12;
    }

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")] private static extern IntPtr XInternAtom(IntPtr display, string atomName, bool onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XSendEvent(IntPtr display, IntPtr w, bool propagate, long eventMask, ref XClientMessageEvent eventSend);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);

    private static void ApplyLinuxSkipSwitcher(IntPtr xid)
    {
        try
        {
            var dpy = XOpenDisplay(IntPtr.Zero);
            if (dpy == IntPtr.Zero) return;
            try
            {
                var wmState = XInternAtom(dpy, "_NET_WM_STATE", false);
                var skipTaskbar = XInternAtom(dpy, "_NET_WM_STATE_SKIP_TASKBAR", false);
                var skipPager = XInternAtom(dpy, "_NET_WM_STATE_SKIP_PAGER", false);
                var sticky = XInternAtom(dpy, "_NET_WM_STATE_STICKY", false);
                var above = XInternAtom(dpy, "_NET_WM_STATE_ABOVE", false);
                var root = XDefaultRootWindow(dpy);

                const long mask = 0x00100000L | 0x00080000L; // SubstructureRedirectMask | SubstructureNotifyMask

                var ev1 = new XClientMessageEvent
                {
                    Type = 33, // ClientMessage
                    SendEvent = 1,
                    Display = dpy,
                    Window = xid,
                    MessageType = wmState,
                    Format = 32,
                    Data0 = (IntPtr)1, // _NET_WM_STATE_ADD
                    Data1 = skipTaskbar,
                    Data2 = skipPager,
                    Data3 = (IntPtr)1,
                };
                _ = XSendEvent(dpy, root, false, mask, ref ev1);

                var ev2 = new XClientMessageEvent
                {
                    Type = 33,
                    SendEvent = 1,
                    Display = dpy,
                    Window = xid,
                    MessageType = wmState,
                    Format = 32,
                    Data0 = (IntPtr)1, // _NET_WM_STATE_ADD
                    Data1 = sticky,
                    Data2 = above,
                    Data3 = (IntPtr)1,
                };
                _ = XSendEvent(dpy, root, false, mask, ref ev2);
                _ = XFlush(dpy);
            }
            finally
            {
                _ = XCloseDisplay(dpy);
            }
        }
        catch { }
    }

    public bool IsClickThrough => _clickThrough;

    public void SetClickThrough(bool enable)
    {
        _clickThrough = enable;
        _state.ClickThrough = enable;
        _state.Save();
        if (OperatingSystem.IsWindows())
        {
            var handle = TryGetPlatformHandle();
            if (handle is not null && handle.Handle != IntPtr.Zero)
                ApplyWindowsExStyle(handle.Handle, enable);
        }
        UpdateMenuLabels();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        ApplyPlatformWindowHints();
        if (_state.X.HasValue && _state.Y.HasValue)
        {
            _anchorPos = new PixelPoint(_state.X.Value, _state.Y.Value);
            Position = _anchorPos;
        }
        else
        {
            PlaceDefaultTopRight();
        }
    }

    private void StepPixelShift()
    {
        if (!_pixelShift || _dragging || !IsVisible) return;
        _pixelShiftStep = (_pixelShiftStep + 1) % PixelShiftOrbit.Length;
        var (dx, dy) = PixelShiftOrbit[_pixelShiftStep];
        Position = new PixelPoint(_anchorPos.X + dx, _anchorPos.Y + dy);
    }

    private void PlaceDefaultTopRight()
    {
        var screen = Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var w = Math.Max(360, (int)Math.Ceiling(Bounds.Width * screen.Scaling));
        _anchorPos = new PixelPoint(Math.Max(area.X + 16, area.Right - w - 28), area.Y + 24);
        _pixelShiftStep = 0;
        Position = _anchorPos;
        SaveCurrentPos();
    }

    private void SaveCurrentPos()
    {
        _anchorPos = Position;
        _pixelShiftStep = 0;
        _state.X = _anchorPos.X;
        _state.Y = _anchorPos.Y;
        if (_activeGpuMode == GpuMode.IGpu)
        {
            _state.IGpuX = _anchorPos.X;
            _state.IGpuY = _anchorPos.Y;
        }
        else
        {
            _state.DGpuX = _anchorPos.X;
            _state.DGpuY = _anchorPos.Y;
        }
        _state.Save();
    }

    private bool _syncingOpacity;
    private bool _isTransparent;

    private void ApplyOpacity(double alpha, bool save = true)
    {
        alpha = Math.Clamp(alpha, 0.0, 0.95);
        var pct = (int)Math.Round(alpha * 100);
        _syncingOpacity = true;
        SldOpacity.Value = pct;
        LblOpacityPct.Text = $"{pct}%";
        _syncingOpacity = false;

        var isTransparent = alpha <= 0.05;
        _isTransparent = isTransparent;
        var needsShadow = alpha <= 0.30;

        if (isTransparent)
        {
            RootCard.Background = Brushes.Transparent;
            RootCard.BorderBrush = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        }
        else
        {
            var aByte = (byte)Math.Round(alpha * 255);
            var borderAlpha = (byte)Math.Round(Math.Clamp(alpha * 0.25, 0, 0.25) * 255);
            RootCard.Background = new SolidColorBrush(Color.FromArgb(aByte, 0x11, 0x13, 0x1A));
            RootCard.BorderBrush = new SolidColorBrush(Color.FromArgb(borderAlpha, 0xFF, 0xFF, 0xFF));
            TransparencyLevelHint =
            [
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Mica,
                WindowTransparencyLevel.Blur,
                WindowTransparencyLevel.Transparent,
            ];
        }

        if (OperatingSystem.IsWindows())
        {
            var handle = TryGetPlatformHandle();
            if (handle is not null && handle.Handle != IntPtr.Zero)
                ApplyWindowsDwmFrame(handle.Handle, isTransparent);
        }

        if (needsShadow)
        {
            ContentStack.Effect = new DropShadowEffect
            {
                BlurRadius = 6,
                Color = Color.Parse("#F2000000"),
                OffsetX = 0,
                OffsetY = 1,
                Opacity = 1.0,
            };
            var brightLabel = Brush.Parse("#E2E8F0");
            LblDGpu.Foreground = brightLabel;
            LblVram.Foreground = brightLabel;
            LblIGpu.Foreground = brightLabel;
            LblIGpuVram.Foreground = brightLabel;
            LblRam.Foreground = brightLabel;
            DGpuVramPctText.Foreground = TextPrimary;
            IGpuVramPctText.Foreground = TextPrimary;
            DGpuVramMetaText.Foreground = brightLabel;
            IGpuVramMetaText.Foreground = brightLabel;
            IGpuMetaText.Foreground = brightLabel;
            SysRamMetaText.Foreground = brightLabel;
        }
        else
        {
            ContentStack.Effect = null;
            var mutedLabel = Brush.Parse("#94A3B8");
            LblDGpu.Foreground = mutedLabel;
            LblVram.Foreground = mutedLabel;
            LblIGpu.Foreground = mutedLabel;
            LblIGpuVram.Foreground = mutedLabel;
            LblRam.Foreground = mutedLabel;
            DGpuVramPctText.Foreground = TextMuted;
            IGpuVramPctText.Foreground = TextMuted;
            DGpuVramMetaText.Foreground = Dim;
            IGpuVramMetaText.Foreground = Dim;
            IGpuMetaText.Foreground = Dim;
            SysRamMetaText.Foreground = Dim;
        }

        if (save)
        {
            _state.Opacity = alpha;
            _state.Save();
        }
    }

    private void OnSnapshot(GpuTelemetrySnapshot snap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_autoHideFullscreen)
            {
                var fs = IsForegroundFullscreen();
                if (fs && IsVisible)
                {
                    _hiddenByFullscreen = true;
                    Hide();
                    return;
                }
                if (!fs && _hiddenByFullscreen)
                {
                    _hiddenByFullscreen = false;
                    Show();
                }
            }

            _lastSnapshot = snap;
            _isIdle = snap.DGpuUtil < _service.Config.UtilBusyPct &&
                      snap.VramUsedGb < _service.Config.VramBusyGb &&
                      !snap.IsPaused;
            UpdateIdleDim();

            var monoBar = Brush.Parse("#CBD5E1");
            var monoDim = Brush.Parse("#94A3B8");
            var accent = snap.IsPaused ? Rose : (_monochrome ? monoBar : ResolveBrush(snap.ColorKey));
            StatusDot.Fill = accent;
            StatusGlow.Stroke = accent;
            TitleText.Text = snap.IsPaused ? $"Paused · {snap.Label}" : snap.Label;

            var dCol = snap.IsPaused ? Rose : (_monochrome ? monoBar : (snap.DGpuUtil >= 85 ? Amber : (snap.DGpuUtil >= 40 ? Sky : Emerald)));
            DGpuPctText.Text = $"{snap.DGpuUtil}%";
            DGpuPctText.Foreground = snap.IsPaused ? Rose : (_monochrome ? TextPrimary : (snap.DGpuUtil >= 85 ? Amber : TextPrimary));
            var barMax = GetBarMaxWidth();
            DGpuBarFill.Width = barMax * Math.Clamp(snap.DGpuUtil, 0, 100) / 100.0;
            DGpuBarFill.Background = dCol;
            UpdateSparkline(DGpuSparkline, _dGpuHistory, snap.DGpuUtil, 13.0);
            ToolTip.SetTip(DGpuVramTrack, snap.TopVramTooltip);
            ToolTip.SetTip(DGpuVramMetaText, snap.TopVramTooltip);
            ToolTip.SetTip(SysRamTrack, snap.TopRamTooltip);
            ToolTip.SetTip(SysRamMetaText, snap.TopRamTooltip);
            if (snap.VramTotalGb > 0)
            {
                DGpuMetaText.Text = snap.TempC > 0 ? $"{snap.Watts}W · {snap.TempC}°C" : $"{snap.Watts}W";
                DGpuMetaText.Foreground = _monochrome ? monoDim : (snap.TempC >= 85 ? Rose : (snap.TempC >= 75 ? Amber : TextMuted));
            }
            else
            {
                DGpuMetaText.Text = "no NVIDIA";
                DGpuMetaText.Foreground = Dim;
            }

            if (snap.VramTotalGb > 0)
            {
                var dvPct = (int)Math.Round(Math.Clamp(snap.VramUsedGb / snap.VramTotalGb, 0, 1) * 100);
                var dvCol = snap.IsPaused ? Rose : (_monochrome ? monoDim : (dvPct >= 85 ? Amber : (dvPct >= 40 ? Sky : Emerald)));
                DGpuVramPctText.Text = $"{dvPct}%";
                DGpuVramBarFill.Width = barMax * dvPct / 100.0;
                DGpuVramBarFill.Background = dvCol;
                DGpuVramMetaText.Text = $"{snap.VramUsedGb:0.0}/{snap.VramTotalGb:0}G";
                UpdateSparkline(DGpuVramSparkline, _dGpuVramHistory, dvPct, 11.0);
            }
            else
            {
                DGpuVramPctText.Text = "--%";
                DGpuVramBarFill.Width = 0;
                DGpuVramMetaText.Text = "--/--G";
            }

            if (snap.IGpuUtil.HasValue)
            {
                var iu = snap.IGpuUtil.Value;
                var iCol = _monochrome ? monoBar : (iu >= 85 ? Amber : (iu >= 40 ? Sky : Emerald));
                IGpuPctText.Text = $"{iu}%";
                IGpuBarFill.Width = barMax * Math.Clamp(iu, 0, 100) / 100.0;
                IGpuBarFill.Background = iCol;
                UpdateSparkline(IGpuSparkline, _iGpuHistory, iu, 13.0);
            }
            else
            {
                IGpuPctText.Text = "--%";
                IGpuBarFill.Width = 0;
            }

            IGpuMetaText.Text = snap.IGpuVramTotalGb > 0 ? "Radeon" : snap.IGpuMeta;

            if (snap.IGpuVramTotalGb > 0)
            {
                var ivPct = (int)Math.Round(Math.Clamp(snap.IGpuVramUsedGb / snap.IGpuVramTotalGb, 0, 1) * 100);
                var ivCol = _monochrome ? monoDim : (ivPct >= 85 ? Amber : (ivPct >= 40 ? Sky : Emerald));
                IGpuVramPctText.Text = $"{ivPct}%";
                IGpuVramBarFill.Width = barMax * ivPct / 100.0;
                IGpuVramBarFill.Background = ivCol;
                IGpuVramMetaText.Text = $"{snap.IGpuVramUsedGb:0.0}/{snap.IGpuVramTotalGb:0.0}G";
                UpdateSparkline(IGpuVramSparkline, _iGpuVramHistory, ivPct, 11.0);
            }
            else
            {
                IGpuVramPctText.Text = "--%";
                IGpuVramBarFill.Width = 0;
                IGpuVramMetaText.Text = "--/--G";
            }

            if (snap.SysRamTotalGb > 0)
            {
                var srPct = (int)Math.Round(Math.Clamp(snap.SysRamUsedGb / snap.SysRamTotalGb, 0, 1) * 100);
                var srCol = _monochrome ? monoBar : (srPct >= 85 ? Amber : (srPct >= 50 ? Sky : Emerald));
                SysRamPctText.Text = $"{srPct}%";
                SysRamBarFill.Width = barMax * srPct / 100.0;
                SysRamBarFill.Background = srCol;
                SysRamMetaText.Text = $"{snap.SysRamUsedGb:0.0}/{snap.SysRamTotalGb:0}G";
                UpdateSparkline(SysRamSparkline, _sysRamHistory, srPct, 13.0);
            }
            else
            {
                SysRamPctText.Text = "--%";
                SysRamBarFill.Width = 0;
                SysRamMetaText.Text = "--/--G";
            }

            if (_expanded)
            {
                RenderQueue(SortQueue(snap.QueueItems));
            }
        });
    }

    private List<QueueItem> SortQueue(IReadOnlyList<QueueItem> items)
    {
        if (items.Count <= 1 || (items.Count == 1 && items[0].Name == "Queue empty"))
        {
            return [.. items];
        }

        var rank = _state.QueueOrder
            .Select((name, idx) => (name, idx))
            .ToDictionary(x => x.name, x => x.idx, StringComparer.OrdinalIgnoreCase);

        return items
            .OrderBy(i => rank.ContainsKey(i.Name) ? 0 : 1)
            .ThenBy(i => rank.GetValueOrDefault(i.Name, int.MaxValue))
            .ToList();
    }

    private void RenderQueue(List<QueueItem> rows)
    {
        if (_currentQueue.SequenceEqual(rows)) return;
        _currentQueue = [.. rows];
        QueueListPanel.Children.Clear();

        var isEmpty = rows.Count == 1 && rows[0].Name == "Queue empty";
        var showArrows = !isEmpty && rows.Count > 1;

        for (var i = 0; i < rows.Count; i++)
        {
            var idx = i;
            var item = rows[i];

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 4),
                Background = Brushes.Transparent,
                Cursor = showArrows ? new Cursor(StandardCursorType.SizeNorthSouth) : Cursor.Default,
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };

            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = ResolveBrush(item.ColorKey),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(dot, 0);
            grid.Children.Add(dot);

            var nameLbl = new TextBlock
            {
                Text = item.Name,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = isEmpty ? TextMuted : TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(nameLbl, 1);
            grid.Children.Add(nameLbl);

            var statusLbl = new TextBlock
            {
                Text = item.Status,
                FontSize = 11,
                Foreground = isEmpty ? Dim : TextMuted,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, showArrows ? 8 : 0, 0),
            };
            Grid.SetColumn(statusLbl, 2);
            grid.Children.Add(statusLbl);

            if (showArrows)
            {
                var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                var upBtn = new Button { Classes = { "q-arrow" }, IsEnabled = idx > 0 };
                upBtn.Content = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(ChevUpData),
                    Stroke = idx > 0 ? TextMuted : Dim,
                    StrokeThickness = 1.4,
                    StrokeLineCap = PenLineCap.Round,
                    Width = 8,
                    Height = 8,
                    Stretch = Stretch.Uniform,
                };
                upBtn.Click += (_, _) => MoveQueueItem(idx, idx - 1);

                var downBtn = new Button { Classes = { "q-arrow" }, IsEnabled = idx < rows.Count - 1 };
                downBtn.Content = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(ChevDownData),
                    Stroke = idx < rows.Count - 1 ? TextMuted : Dim,
                    StrokeThickness = 1.4,
                    StrokeLineCap = PenLineCap.Round,
                    Width = 8,
                    Height = 8,
                    Stretch = Stretch.Uniform,
                };
                downBtn.Click += (_, _) => MoveQueueItem(idx, idx + 1);

                arrows.Children.Add(upBtn);
                arrows.Children.Add(downBtn);
                Grid.SetColumn(arrows, 3);
                grid.Children.Add(arrows);

                rowBorder.PointerPressed += (_, e) =>
                {
                    if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                    {
                        _dragQueueIdx = idx;
                        e.Handled = true;
                    }
                };
                rowBorder.PointerEntered += (_, _) =>
                {
                    if (_dragQueueIdx >= 0 && _dragQueueIdx != idx)
                    {
                        var from = _dragQueueIdx;
                        _dragQueueIdx = idx;
                        MoveQueueItem(from, idx);
                    }
                };
                rowBorder.PointerReleased += (_, _) => _dragQueueIdx = -1;
            }

            rowBorder.Child = grid;
            QueueListPanel.Children.Add(rowBorder);
        }
    }

    private void MoveQueueItem(int fromIdx, int toIdx)
    {
        if (fromIdx < 0 || fromIdx >= _currentQueue.Count || toIdx < 0 || toIdx >= _currentQueue.Count || fromIdx == toIdx)
        {
            return;
        }

        var list = new List<QueueItem>(_currentQueue);
        var item = list[fromIdx];
        list.RemoveAt(fromIdx);
        list.Insert(toIdx, item);
        _state.QueueOrder = list.Select(r => r.Name).ToList();
        _state.Save();
        RenderQueue(list);
    }

    private static IBrush ResolveBrush(string? key) => (key ?? string.Empty).ToLowerInvariant() switch
    {
        "amber" => Amber,
        "blue" or "llm" => Sky,
        "purple" or "other" => Purple,
        "red" or "paused" => Rose,
        "dim" => Dim,
        _ => Emerald,
    };

    private void OnPauseClick(object? sender, RoutedEventArgs e)
    {
        var paused = _service.TogglePause();
        PauseIcon.Data = Geometry.Parse(paused ? PlayPathData : PausePathData);
        if (paused)
        {
            PauseIcon.Fill = Rose;
            PauseIcon.Stroke = Rose;
            PauseIcon.StrokeThickness = 0.8;
            BtnPause.Classes.Add("paused");
        }
        else
        {
            PauseIcon.Fill = null;
            PauseIcon.Stroke = Brush.Parse("#CBD5E1");
            PauseIcon.StrokeThickness = 1.75;
            BtnPause.Classes.Remove("paused");
        }

        if (_lastSnapshot is not null)
        {
            OnSnapshot(_lastSnapshot with { IsPaused = paused });
        }
    }

    private void OnToggleQueueClick(object? sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        QueueDrawer.IsVisible = _expanded;
        ExpandIcon.Data = Geometry.Parse(_expanded ? ChevUpData : ChevDownData);
        if (_expanded && _lastSnapshot is not null)
        {
            _currentQueue.Clear();
            RenderQueue(SortQueue(_lastSnapshot.QueueItems));
        }
    }

    private void OnHideClick(object? sender, RoutedEventArgs e)
    {
        Hide();
        HiddenByUser?.Invoke();
    }

    private void OnOpacitySliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncingOpacity || !IsLoaded) return;
        ApplyOpacity(e.NewValue / 100.0);
    }

    private void ApplyResizableMode(bool restoreSize = false)
    {
        CanResize = _resizable;
        ResizeGrip.IsVisible = _resizable;
        if (_state.Width is >= 220 && _state.Height is >= 48)
        {
            if (restoreSize)
            {
                SizeToContent = SizeToContent.Manual;
                Width = _state.Width.Value;
                Height = _state.Height.Value;
            }
        }
        else if (_resizable && SizeToContent == SizeToContent.WidthAndHeight && Bounds.Width >= 220 && Bounds.Height >= 48)
        {
            Width = Bounds.Width;
            Height = Bounds.Height;
            SizeToContent = SizeToContent.Manual;
        }
    }

    private void OnToggleResizableClick(object? sender, RoutedEventArgs e)
    {
        _resizable = !_resizable;
        _state.Resizable = _resizable;
        if (!_resizable && SizeToContent == SizeToContent.Manual)
        {
            _state.Width = Bounds.Width;
            _state.Height = Bounds.Height;
        }
        _state.Save();
        ApplyResizableMode(restoreSize: false);
        UpdateMenuLabels();
    }

    private void OnResetSizeClick(object? sender, RoutedEventArgs e)
    {
        _state.Width = null;
        _state.Height = null;
        _state.Save();
        Width = double.NaN;
        Height = double.NaN;
        SizeToContent = SizeToContent.WidthAndHeight;
        ApplyResponsiveLayout(360, 160);
    }

    private void OnOverlaySizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
        if (_lastSnapshot is not null)
        {
            var barMax = GetBarMaxWidth();
            DGpuBarFill.Width = barMax * Math.Clamp(_lastSnapshot.DGpuUtil, 0, 100) / 100.0;
            if (_lastSnapshot.VramTotalGb > 0)
            {
                var dvPct = (int)Math.Round(Math.Clamp(_lastSnapshot.VramUsedGb / _lastSnapshot.VramTotalGb, 0, 1) * 100);
                DGpuVramBarFill.Width = barMax * dvPct / 100.0;
            }
            if (_lastSnapshot.IGpuUtil.HasValue)
            {
                IGpuBarFill.Width = barMax * Math.Clamp(_lastSnapshot.IGpuUtil.Value, 0, 100) / 100.0;
            }
            if (_lastSnapshot.IGpuVramTotalGb > 0)
            {
                var ivPct = (int)Math.Round(Math.Clamp(_lastSnapshot.IGpuVramUsedGb / _lastSnapshot.IGpuVramTotalGb, 0, 1) * 100);
                IGpuVramBarFill.Width = barMax * ivPct / 100.0;
            }
            if (_lastSnapshot.SysRamTotalGb > 0)
            {
                var srPct = (int)Math.Round(Math.Clamp(_lastSnapshot.SysRamUsedGb / _lastSnapshot.SysRamTotalGb, 0, 1) * 100);
                SysRamBarFill.Width = barMax * srPct / 100.0;
            }
            UpdateSparkline(DGpuSparkline, _dGpuHistory, _lastSnapshot.DGpuUtil, 13.0, append: false);
            UpdateSparkline(DGpuVramSparkline, _dGpuVramHistory, 0, 11.0, append: false);
            UpdateSparkline(IGpuSparkline, _iGpuHistory, 0, 13.0, append: false);
            UpdateSparkline(IGpuVramSparkline, _iGpuVramHistory, 0, 11.0, append: false);
            UpdateSparkline(SysRamSparkline, _sysRamHistory, 0, 13.0, append: false);
        }
    }

    private void ApplyResponsiveLayout(double width, double height)
    {
        var scale = width < 340 ? Math.Clamp(width / 340.0, 0.55, 1.0) : 1.0;
        ScaleHost.LayoutTransform = new ScaleTransform(scale, scale);

        var effectiveHeight = height / scale;
        var shortStrip = SizeToContent == SizeToContent.Manual && effectiveHeight < 105;
        var hideMeters = _compact || shortStrip;
        MeterGrid.IsVisible = !hideMeters;

        var narrow = width < 210;
        DGpuMetaText.IsVisible = !narrow;
        DGpuVramMetaText.IsVisible = !narrow;
        IGpuMetaText.IsVisible = !narrow;
        IGpuVramMetaText.IsVisible = !narrow;
        SysRamMetaText.IsVisible = !narrow;
        RootCard.Padding = narrow ? new Thickness(10, 8) : new Thickness(16, 13);
    }

    private void OnResizeGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_resizable || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        _resizing = true;
        if (SizeToContent != SizeToContent.Manual)
        {
            Width = Bounds.Width;
            Height = Bounds.Height;
            SizeToContent = SizeToContent.Manual;
        }
        _resizeStartScreen = this.PointToScreen(e.GetPosition(this));
        _resizeStartW = Bounds.Width;
        _resizeStartH = Bounds.Height;
        e.Pointer.Capture(ResizeGrip);
    }

    private void OnResizeGripMoved(object? sender, PointerEventArgs e)
    {
        if (!_resizing) return;
        e.Handled = true;
        var cur = this.PointToScreen(e.GetPosition(this));
        var scale = Screens.Primary?.Scaling ?? 1.0;
        Width = Math.Max(MinWidth, _resizeStartW + (cur.X - _resizeStartScreen.X) / scale);
        Height = Math.Max(MinHeight, _resizeStartH + (cur.Y - _resizeStartScreen.Y) / scale);
    }

    private void OnResizeGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_resizing) return;
        e.Handled = true;
        _resizing = false;
        e.Pointer.Capture(null);
        _state.Width = Width;
        _state.Height = Height;
        _state.Save();
    }

    public void SetActiveGpuMode(GpuMode mode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var changed = _activeGpuMode != mode;
            _activeGpuMode = mode;
            var isIGpu = mode == GpuMode.IGpu;
            GpuBadgeText.Text = isIGpu ? "iG" : "dG";
            if (_monochrome)
            {
                GpuBadgeText.Foreground = TextPrimary;
                GpuBadge.Background = Brush.Parse("#26E2E8F0");
            }
            else
            {
                GpuBadgeText.Foreground = isIGpu ? Emerald : Sky;
                GpuBadge.Background = Brush.Parse(isIGpu ? "#2634D399" : "#2638BDF8");
            }

            if (changed)
            {
                var savedX = isIGpu ? _state.IGpuX : _state.DGpuX;
                var savedY = isIGpu ? _state.IGpuY : _state.DGpuY;
                if (savedX.HasValue && savedY.HasValue)
                {
                    _anchorPos = new PixelPoint(savedX.Value, savedY.Value);
                    _pixelShiftStep = 0;
                    Position = _anchorPos;
                }
            }
        });
    }

    private void OnToggleMonochromeClick(object? sender, RoutedEventArgs e)
    {
        _monochrome = !_monochrome;
        _state.Monochrome = _monochrome;
        _state.Save();
        UpdateMenuLabels();
        SetActiveGpuMode(_activeGpuMode);
        if (_lastSnapshot is not null) OnSnapshot(_lastSnapshot);
    }

    public void ShowWarning(string message, int durationMs = 4500)
    {
        Dispatcher.UIThread.Post(() =>
        {
            WarningText.Text = message;
            WarningBanner.IsVisible = true;
            UpdateIdleDim();

            _warningTimer?.Stop();
            _warningTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs) };
            _warningTimer.Tick += (_, _) =>
            {
                _warningTimer.Stop();
                WarningBanner.IsVisible = false;
                UpdateIdleDim();
            };
            _warningTimer.Start();
        });
    }

    private void UpdateIdleDim()
    {
        var shouldDim = _idleDim && _isIdle && !_isHovered && !_expanded && !WarningBanner.IsVisible;
        ContentStack.Opacity = shouldDim ? 0.45 : 1.0;
    }

    private void OnToggleIdleDimClick(object? sender, RoutedEventArgs e)
    {
        _idleDim = !_idleDim;
        _state.IdleDim = _idleDim;
        _state.Save();
        UpdateIdleDim();
        UpdateMenuLabels();
    }

    private void OnCardPointerEntered(object? sender, PointerEventArgs e)
    {
        _isHovered = true;
        ActionButtons.Opacity = 1.0;
        UpdateIdleDim();
    }

    private void OnCardPointerExited(object? sender, PointerEventArgs e)
    {
        _isHovered = false;
        ActionButtons.Opacity = 0.2;
        UpdateIdleDim();
    }

    private void OnReloadConfigClick(object? sender, RoutedEventArgs e)
    {
        _service.ReloadConfig();
        _currentQueue.Clear();
    }

    private void OnOpenConfigFolderClick(object? sender, RoutedEventArgs e)
    {
        var dir = System.IO.Path.GetDirectoryName(OverlayConfig.SourcesConfigPath)!;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }

    private void UpdateSparkline(Polyline line, Queue<int> history, int utilPct, double height, bool append = true)
    {
        if (append)
        {
            history.Enqueue(Math.Clamp(utilPct, 0, 100));
            while (history.Count > SparklineMaxSamples) history.Dequeue();
        }

        var pts = new Points();
        var count = history.Count;
        if (count >= 2)
        {
            var barMax = GetBarMaxWidth();
            var step = barMax / (SparklineMaxSamples - 1);
            var startX = barMax - (count - 1) * step;
            var i = 0;
            foreach (var v in history)
            {
                var x = startX + i * step;
                var y = (height - 1.0) - (v / 100.0) * (height - 2.0);
                pts.Add(new Point(x, y));
                i++;
            }
        }
        line.Points = pts;
    }

    private void OnGpuBadgeDoubleTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
        ToggleDisplayRequested?.Invoke();
    }

    private void SnapToCorner(bool right, bool bottom)
    {
        var screen = Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var w = Math.Max(360, (int)Math.Ceiling(Bounds.Width * screen.Scaling));
        var h = Math.Max(140, (int)Math.Ceiling(Bounds.Height * screen.Scaling));
        var x = right ? Math.Max(area.X + 16, area.Right - w - 28) : area.X + 24;
        var y = bottom ? Math.Max(area.Y + 16, area.Bottom - h - 28) : area.Y + 24;
        _anchorPos = new PixelPoint(x, y);
        _pixelShiftStep = 0;
        Position = _anchorPos;
        SaveCurrentPos();
    }

    private void OnSnapTopLeftClick(object? sender, RoutedEventArgs e) => SnapToCorner(right: false, bottom: false);
    private void OnSnapBottomLeftClick(object? sender, RoutedEventArgs e) => SnapToCorner(right: false, bottom: true);
    private void OnSnapBottomRightClick(object? sender, RoutedEventArgs e) => SnapToCorner(right: true, bottom: true);
    private void OnResetPositionClick(object? sender, RoutedEventArgs e) => PlaceDefaultTopRight();

    private void OnToggleLockClick(object? sender, RoutedEventArgs e)
    {
        _locked = !_locked;
        _state.Locked = _locked;
        _state.Save();
        UpdateMenuLabels();
    }

    private void OnToggleCompactClick(object? sender, RoutedEventArgs e)
    {
        _compact = !_compact;
        _state.Compact = _compact;
        _state.Save();
        ApplyCompactMode();
        UpdateMenuLabels();
    }

    private void OnToggleAutoHideClick(object? sender, RoutedEventArgs e)
    {
        _autoHideFullscreen = !_autoHideFullscreen;
        _state.AutoHideFullscreen = _autoHideFullscreen;
        _state.Save();
        if (!_autoHideFullscreen && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            Show();
        }
        UpdateMenuLabels();
    }

    private void OnToggleClickThroughClick(object? sender, RoutedEventArgs e) => SetClickThrough(!_clickThrough);

    private void OnTogglePixelShiftClick(object? sender, RoutedEventArgs e)
    {
        _pixelShift = !_pixelShift;
        _state.PixelShift = _pixelShift;
        _state.Save();
        if (_pixelShift)
        {
            _pixelShiftTimer?.Start();
        }
        else
        {
            _pixelShiftTimer?.Stop();
            _pixelShiftStep = 0;
            Position = _anchorPos;
        }
        UpdateMenuLabels();
    }
    private struct WinRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public WinRect Monitor; public WinRect Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out WinRect lpRect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
    [DllImport("user32.dll")] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    private bool IsForegroundFullscreen()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var own = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (fg == own) return false;

        var cls = new System.Text.StringBuilder(64);
        _ = GetClassName(fg, cls, cls.Capacity);
        var clsName = cls.ToString();
        if (clsName is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        if (!GetWindowRect(fg, out var r)) return false;
        var mon = MonitorFromWindow(fg, 2); // MONITOR_DEFAULTTONEAREST
        if (mon == IntPtr.Zero) return false;
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;

        return r.Left <= mi.Monitor.Left && r.Top <= mi.Monitor.Top &&
               r.Right >= mi.Monitor.Right && r.Bottom >= mi.Monitor.Bottom;
    }

    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_locked && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            _dragging = true;
            _dragStartScreen = this.PointToScreen(e.GetPosition(this));
            _dragStartWin = Position;
            e.Pointer.Capture(RootCard);
        }
    }

    private void OnCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        var cur = this.PointToScreen(e.GetPosition(this));
        Position = new PixelPoint(
            _dragStartWin.X + (cur.X - _dragStartScreen.X),
            _dragStartWin.Y + (cur.Y - _dragStartScreen.Y));
    }

    private void OnCardPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragQueueIdx = -1;
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        SaveCurrentPos();
    }

    protected override void OnClosed(EventArgs e)
    {
        _pixelShiftTimer?.Stop();
        _warningTimer?.Stop();
        _service.SnapshotUpdated -= OnSnapshot;
        base.OnClosed(e);
    }
}
