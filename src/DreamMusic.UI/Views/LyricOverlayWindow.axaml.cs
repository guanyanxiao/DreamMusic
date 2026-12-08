using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace DreamMusic.Views;

/// <summary>电脑端透明歌词窗口；解锁时歌词可交互，锁定时整窗穿透。手机端不使用。</summary>
public partial class LyricOverlayWindow : Window
{
    private bool _transparencyFailureReported;
    private bool _locked;
    private LyricOverlayLockWindow? _lockButtonWindow;
    private readonly DispatcherTimer _toolbarHideTimer;

    public LyricPanel Lyric => LyricHost;
    public event Action? TransparencySetupFailed;
    public event Action? InputSetupFailed;
    public event Action? LockHotKeySetupFailed;
    public event Action? SettingsRequested;

    public bool IsLocked => _locked;

    public LyricOverlayWindow()
    {
        InitializeComponent();
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        TransparencyBackgroundFallback = Brushes.Transparent;
        _toolbarHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _toolbarHideTimer.Tick += (_, _) =>
        {
            _toolbarHideTimer.Stop();
            ToolStrip.IsVisible = false;
        };
        LyricHost.PointerEntered += LyricHost_PointerEntered;
        LyricHost.PointerExited += ScheduleToolbarHide;
        ToolStrip.PointerEntered += ToolStrip_PointerEntered;
        ToolStrip.PointerExited += ScheduleToolbarHide;
        Opened += (_, _) =>
        {
            ClearSystemBackdrop();
            if (TryInstallHitTesting())
            {
                if (TryGetPlatformHandle() is not { } handle ||
                    App.WindowInputController?.TryRegisterLockToggleHotKey(
                        handle.Handle,
                        ToggleLockFromHotKey) != true)
                    LockHotKeySetupFailed?.Invoke();

                if (SetLocked(_locked))
                    Dispatcher.UIThread.Post(VerifyTransparency, DispatcherPriority.Background);
                else
                    InputSetupFailed?.Invoke();
            }
            else
                InputSetupFailed?.Invoke();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(IsVisible))
            {
                if (!IsVisible)
                {
                    HideToolbar();
                    _lockButtonWindow?.Hide();
                }
                else
                {
                    UpdateLockButtonWindow();
                }
                return;
            }

            if (e.Property.Name != nameof(TopLevel.ActualTransparencyLevel) || !IsVisible)
                return;

            if (ActualTransparencyLevel == WindowTransparencyLevel.Transparent)
                _transparencyFailureReported = false;
            else
                ReportTransparencySetupFailure();
        };
        PositionChanged += (_, _) => PositionLockButtonWindow();
        SizeChanged += (_, _) =>
        {
            PositionLockButtonWindow();
            PositionToolStrip();
        };
        Closing += (_, _) =>
        {
            _toolbarHideTimer.Stop();
            _lockButtonWindow?.Close();
            if (TryGetPlatformHandle() is { } handle)
                App.WindowInputController?.ReleaseWindow(handle.Handle);
        };
    }

    private void ClearSystemBackdrop()
    {
        if (!OperatingSystem.IsWindows()) return;

        var handle = TryGetPlatformHandle();
        if (handle == null ||
            App.WindowBackdropController?.TryClearSystemBackdrop(handle.Handle) != true)
            ReportTransparencySetupFailure();
    }

    private bool TryInstallHitTesting()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        if (TryGetPlatformHandle() is not { } handle)
            return false;

        return App.WindowInputController?.TrySetHitTestCallback(
            handle.Handle,
            (x, y) =>
                !_locked &&
                (LyricHost.ContainsLyricText(new Point(x, y)) ||
                 (ToolStrip.IsVisible && ToolStrip.Bounds.Contains(new Point(x, y))))) == true;
    }

    public bool SetLocked(bool locked)
    {
        if (TryGetPlatformHandle() is not { } handle)
        {
            if (IsVisible)
                return false;

            _locked = locked;
            UpdateLockControls();
            return true;
        }

        if (App.WindowInputController?.TrySetLocked(handle.Handle, locked) == true)
        {
            _locked = locked;
            UpdateLockControls();
            return true;
        }

        return false;
    }

    private void VerifyTransparency()
    {
        if (IsVisible &&
            ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
            ReportTransparencySetupFailure();
    }

    private void ReportTransparencySetupFailure()
    {
        if (_transparencyFailureReported)
            return;

        _transparencyFailureReported = true;
        TransparencySetupFailed?.Invoke();
    }

    public void ApplyStyle(
        Color lyricColor,
        double fontSize,
        string fontFamily,
        bool bounceEnabled,
        double bounceIntensity)
    {
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        TransparencyBackgroundFallback = Brushes.Transparent;

        double safeFontSize = Math.Clamp(fontSize, 20, 64);
        Width = Math.Clamp(safeFontSize * 20, 820, 1280);
        Height = Math.Clamp(safeFontSize * 4, 190, 280);
        PositionLockButtonWindow();

        LyricHost.SetFontSizes(safeFontSize, safeFontSize * 0.55);
        LyricHost.SetFontFamily(fontFamily);
        LyricHost.SetExpandedMode(false);
        LyricHost.SetSingleLineMode(true);
        LyricHost.SetWindowDragEnabled(!_locked);
        LyricHost.SetBounceIntensity(bounceIntensity);
        LyricHost.SetBounceEnabled(bounceEnabled);
        LyricHost.SetOutlineEnabled(true);
        LyricHost.ApplyStyle(lyricColor);
    }

    private void LyricHost_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (_locked)
            return;

        _toolbarHideTimer.Stop();
        ToolStrip.IsVisible = true;
        PositionToolStrip();
    }

    private void ToolStrip_PointerEntered(object? sender, PointerEventArgs e) =>
        _toolbarHideTimer.Stop();

    private void ScheduleToolbarHide(object? sender, PointerEventArgs e)
    {
        if (!_locked && ToolStrip.IsVisible)
            _toolbarHideTimer.Start();
    }

    private void HideToolbar()
    {
        _toolbarHideTimer.Stop();
        ToolStrip.IsVisible = false;
    }

    private void PositionToolStrip()
    {
        if (!ToolStrip.IsVisible)
            return;

        ToolStrip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size toolSize = ToolStrip.DesiredSize;
        Rect lyricBounds = LyricHost.GetLyricTextBounds()
            ?? new Rect(0, 0, Width, Height);
        double left = lyricBounds.Right + 8;
        if (left + toolSize.Width > Width - 4)
            left = lyricBounds.Left - toolSize.Width - 8;

        left = Math.Clamp(left, 4, Math.Max(4, Width - toolSize.Width - 4));
        double top = lyricBounds.Top + (lyricBounds.Height - toolSize.Height) / 2;
        top = Math.Clamp(top, 4, Math.Max(4, Height - toolSize.Height - 4));
        Canvas.SetLeft(ToolStrip, left);
        Canvas.SetTop(ToolStrip, top);
    }

    private void UpdateLockControls()
    {
        LyricHost.SetWindowDragEnabled(!_locked);
        if (_locked)
        {
            HideToolbar();
            UpdateLockButtonWindow();
        }
        else
        {
            _lockButtonWindow?.Hide();
        }
    }

    private void UpdateLockButtonWindow()
    {
        if (!_locked || !IsVisible)
        {
            _lockButtonWindow?.Hide();
            return;
        }

        if (_lockButtonWindow == null)
        {
            _lockButtonWindow = new LyricOverlayLockWindow();
            _lockButtonWindow.UnlockRequested += () =>
            {
                if (!SetLocked(false))
                    InputSetupFailed?.Invoke();
            };
        }

        PositionLockButtonWindow();
        if (!_lockButtonWindow.IsVisible)
            _lockButtonWindow.Show();
    }

    private void PositionLockButtonWindow()
    {
        if (_lockButtonWindow == null)
            return;

        double scale = RenderScaling > 0 ? RenderScaling : 1;
        int x = Position.X + (int)Math.Round(Math.Max(0, Width - 40) * scale);
        int y = Position.Y + (int)Math.Round((Height - 40) * scale / 2);
        _lockButtonWindow.Position = new PixelPoint(x, y);
        _lockButtonWindow.Width = 40;
        _lockButtonWindow.Height = 40;
    }

    private void ToggleLockFromHotKey()
    {
        if (!SetLocked(!_locked))
            InputSetupFailed?.Invoke();
    }

    private void SettingsToolButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        HideToolbar();
        SettingsRequested?.Invoke();
    }

    private void LockToolButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!SetLocked(true))
            InputSetupFailed?.Invoke();
    }

    private void LyricSettingsMenuItem_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        SettingsRequested?.Invoke();
}
