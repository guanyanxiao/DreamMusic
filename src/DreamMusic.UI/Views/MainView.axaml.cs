using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Animation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DreamMusic.Core;
using DreamMusic.Modules;

namespace DreamMusic.Views;

/// <summary>
/// 主界面。Windows 里被 MainWindow 包着，Android 里直接作为整个应用的主视图。
/// 红线：只有“正在播放且界面可见”时才运行 33ms 渲染计时器；暂停/最小化/切后台/关窗立即停止。
/// </summary>
public partial class MainView : UserControl
{
    private static readonly FilePickerFileType AudioType = new("音频文件")
    {
        Patterns = new[] { "*.mp3", "*.flac", "*.wav", "*.m4a", "*.aac", "*.ogg" },
        MimeTypes = new[] { "audio/*" }
    };

    private static readonly HashSet<string> ScannableAudioExtensions = new(
        new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg" },
        StringComparer.OrdinalIgnoreCase);

    private static readonly FilePickerFileType ImageType = new("图片")
    {
        Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" },
        MimeTypes = new[] { "image/*" }
    };

    // .lrc 在安卓上常被识别成 application/octet-stream，所以直接放开所有类型
    private static readonly FilePickerFileType LyricType = new("歌词文件")
    {
        Patterns = new[] { "*.lrc", "*.txt" },
        MimeTypes = new[] { "*/*" }
    };

    private readonly LifecycleController _lifecycle;
    private readonly ExperimentalRegistry _experimental;
    private readonly AppSettings _settings;
    private readonly SponsorConfig _sponsor = new();
    private readonly LocalAudioSource _localAudio = new();
    private readonly SmartLyricAiModule _smartLyricAi = new();
    private readonly DispatcherTimer _timer;
    private readonly List<IStorageFile> _playlist = new();
    private readonly List<Border> _spectrumBars = new(IAudioSpectrumSource.BandCount);
    private readonly TranslateTransform _playbackControlsTransform = new(0, 0);
    private readonly Slider[] _equalizerSliders;

    private IAudioPlayer? _player;
    private IAudioSpectrumSource? _spectrumSource;
    private float[]? _spectrumValues;
    private IBrush? _spectrumBrush;
    private LyricOverlayWindow? _overlay;
    private TrackInfo? _track;
    private IReadOnlyList<LyricLine> _lines = Array.Empty<LyricLine>();
    private Bitmap? _coverBitmap;
    private Bitmap? _backgroundBitmap;
    private TopLevel? _transparencyTopLevel;
    private string? _activeAudioCachePath;
    private Color _activeLyricColor = Color.Parse("#FF72C7FF");
    private Color _activeAlbumColor = Color.Parse("#FF1C1E24");
    private int _playlistIndex = -1;
    private CancellationTokenSource? _audioDiagnosticsCts;
    private string? _transparencyWarning;

    private long _lastTick;
    private double _phase;
    private bool _attached;
    private bool _renderSuspended;
    private bool _updatingSlider;
    private bool _loadingUi;
    private bool _controlsVisible = true;
    private bool _lyricsVisible = true;
    private bool _playbackControlsVisible = true;
    private bool _updatingColorControls;

    public MainView()
    {
        InitializeComponent();
        _equalizerSliders = new[]
        {
            Eq31Slider, Eq62Slider, Eq125Slider, Eq250Slider, Eq500Slider,
            Eq1000Slider, Eq2000Slider, Eq4000Slider, Eq8000Slider, Eq16000Slider
        };
        _playbackControlsTransform.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(240)
            }
        };
        PlaybackControls.RenderTransform = _playbackControlsTransform;

        _lifecycle = App.Lifecycle;
        _experimental = App.Experimental;
        _settings = App.Settings;

        InlineLyric.ModuleId = "view.lyric_inline";
        _experimental.LyricSources.Add(new ExperimentalOnlineLyricSource());
        _experimental.LyricSources.Add(_smartLyricAi);
        _experimental.AudioSources.Add(new ExperimentalExternalAudioSource());
        _experimental.ApplySettings(_settings);

        _lifecycle.Register(InlineLyric);
        _lifecycle.Register(_smartLyricAi);
        InlineLyric.SeekRequested += SeekToPosition;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += OnTick;
        ConfigureSpectrum();

        if (OperatingSystem.IsAndroid())
        {
            // 手机没有“全透明桌面”和悬浮歌词窗
            RemoveBackdropOption(BackdropMode.AcrylicBlur);
            RemoveBackdropOption(BackdropMode.Transparent);
            var micaOption = BackdropCombo.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag as string == nameof(BackdropMode.MicaLike));
            if (micaOption != null)
                micaOption.Content = "深色背景";
            ToggleOverlayBtn.IsVisible = false;
            GearMenuBtn.Opacity = 1;
            if (_settings.Backdrop is BackdropMode.Transparent or BackdropMode.AcrylicBlur)
                _settings.Backdrop = BackdropMode.MicaLike;
        }

        WireEvents();
        LoadSettingsToUi();
        UpdateLyricAppearance();
        ApplyControlAppearance();
        UpdateLyricsLayout();
        ApplyVisualMode();
        UpdatePlayButton();
        PlayerLayout.SizeChanged += (_, _) => UpdatePlayerLayout();
        MainScrollViewer.SizeChanged += (_, _) => UpdatePlayerLayout();

        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    // ------------------------------------------------------------------ 生命周期

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = true;
        App.SuspendRequested += OnSuspendRequested;
        if (OperatingSystem.IsWindows() && TopLevel.GetTopLevel(this) is { } top)
        {
            _transparencyTopLevel = top;
            top.PropertyChanged += OnTopLevelPropertyChanged;
        }
        ApplyVisualMode(); // 此时才拿得到 TopLevel，用来设置窗口云母/透明
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        App.SuspendRequested -= OnSuspendRequested;
        if (_transparencyTopLevel != null)
        {
            _transparencyTopLevel.PropertyChanged -= OnTopLevelPropertyChanged;
            _transparencyTopLevel = null;
        }
        Shutdown();
    }

    private void OnTopLevelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property.Name == nameof(TopLevel.ActualTransparencyLevel) &&
            sender is TopLevel top)
            UpdateTransparencyStatus(top);
    }

    private void OnSuspendRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _player?.Pause();
            UpdatePlayButton();
            RefreshTimer();
        });
    }

    public void SetRenderingSuspended(bool suspended)
    {
        _renderSuspended = suspended;
        RefreshTimer();
    }

    /// <summary>关窗 / 退出：停计时器、释放播放器、关悬浮歌词窗、清缓存</summary>
    public void Shutdown()
    {
        _timer.Stop();
        _audioDiagnosticsCts?.Cancel();
        _lifecycle.Sleep(InlineLyric.ModuleId);

        if (_player != null)
        {
            _player.Ended -= OnPlayerEnded;
            _player.Dispose();
            _player = null;
        }
        _spectrumSource = null;
        _spectrumValues = null;
        _spectrumBars.Clear();
        SpectrumCanvas.Children.Clear();
        SpectrumCanvas.IsVisible = false;

        var overlay = _overlay;
        _overlay = null;
        overlay?.Close();

        foreach (var file in _playlist)
            file.Dispose();
        _playlist.Clear();
        _backgroundBitmap?.Dispose();
        _backgroundBitmap = null;
        CleanAudioCache();
        _activeAudioCachePath = null;
    }

    /// <summary>
    /// 唯一决定“计时器要不要跑”的地方。
    /// 条件：正在播放 && 界面已显示 && （没最小化 || 悬浮歌词窗可见）
    /// </summary>
    private void RefreshTimer()
    {
        bool overlayVisible = _overlay?.IsVisible == true;
        bool inlineLyricsVisible = !_renderSuspended && LyricsHost.IsVisible && _lyricsVisible;
        bool shouldRun = _player?.IsPlaying == true
                         && _attached
                         && (!_renderSuspended || overlayVisible);

        if (shouldRun)
        {
            _spectrumSource?.SetSpectrumEnabled(true);
            if (inlineLyricsVisible) _lifecycle.WakeUp(InlineLyric.ModuleId);
            else _lifecycle.Sleep(InlineLyric.ModuleId);
            if (overlayVisible) _lifecycle.WakeUp(_overlay!.Lyric.ModuleId);
            else if (_overlay != null) _lifecycle.Sleep(_overlay.Lyric.ModuleId);

            if (!_timer.IsEnabled)
            {
                _lastTick = Stopwatch.GetTimestamp();
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
            _spectrumSource?.SetSpectrumEnabled(false);
            _lifecycle.Sleep(InlineLyric.ModuleId);
            if (_overlay != null) _lifecycle.Sleep(_overlay.Lyric.ModuleId);
        }
        else
        {
            _spectrumSource?.SetSpectrumEnabled(false);
        }
    }

    // ------------------------------------------------------------------ 事件绑定

    private void WireEvents()
    {
        OpenAudioBtn.Click += OpenAudio_Click;
        ScanAudioFolderBtn.Click += ScanAudioFolder_Click;
        PlayPauseBtn.Click += PlayPause_Click;
        PreviousTrackBtn.Click += (_, _) => NavigatePlaylistAsync(-1);
        NextTrackBtn.Click += (_, _) => NavigatePlaylistAsync(1);
        BackTenBtn.Click += (_, _) => SeekBy(-10);
        ForwardTenBtn.Click += (_, _) => SeekBy(10);
        PickLyricBtn.Click += PickLyric_Click;
        TogglePlaybackControlsBtn.Click += (_, _) => TogglePlaybackControls();
        ToggleLyricsBtn.Click += (_, _) => ToggleLyrics();
        GearMenuBtn.Click += (_, _) => GearMenuPanel.IsVisible = !GearMenuPanel.IsVisible;
        ToggleControlsBtn.Click += (_, _) => ToggleControls();
        LyricSettingsBtn.Click += (_, _) => OpenLyricSettings();
        LyricSettingsCloseBtn.Click += (_, _) => CloseLyricSettings();
        LyricSettingsSaveBtn.Click += (_, _) => SaveLyricSettings();
        PlayerButtonSizeSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
                PlayerButtonSizeText.Text = $"{PlayerButtonSizeSlider.Value:0} px";
        };
        PlayerIconSizeSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
                PlayerIconSizeText.Text = $"{PlayerIconSizeSlider.Value:0} px";
        };
        ProgressThicknessSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
                ProgressThicknessText.Text = $"{ProgressThicknessSlider.Value:0} px";
        };
        LyricBounceIntensitySlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
                LyricBounceIntensityText.Text = $"{LyricBounceIntensitySlider.Value:0}%";
        };
        LyricFontSizeSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
                LyricFontSizeText.Text = $"{LyricFontSizeSlider.Value:0} px";
        };
        LyricRedSlider.PropertyChanged += ColorSlider_PropertyChanged;
        LyricGreenSlider.PropertyChanged += ColorSlider_PropertyChanged;
        LyricBlueSlider.PropertyChanged += ColorSlider_PropertyChanged;
        LyricColorInput.TextChanged += (_, _) =>
        {
            if (!_updatingColorControls &&
                Color.TryParse(LyricColorInput.Text, out var color))
                SetColorControls(color);
        };
        ToggleOverlayBtn.Click += ToggleOverlay_Click;
        PickBgBtn.Click += PickBg_Click;
        BackdropCombo.SelectionChanged += BackdropCombo_SelectionChanged;

        ExperimentalBtn.Click += (_, _) => OpenExperimentalPanel();
        ExpCloseBtn.Click += (_, _) => CancelExperimentalChanges();
        ExpSaveBtn.Click += ExpSave_Click;
        AudioEqualizerPresetCombo.SelectionChanged += AudioEqualizerPreset_SelectionChanged;
        AudioEqualizerEnabledCheck.Click += (_, _) => ApplyAudioEqualizerFromUi();
        AudioDiagnosticsBtn.Click += AnalyzeAudio_Click;
        foreach (var slider in _equalizerSliders)
            slider.PropertyChanged += EqualizerSlider_PropertyChanged;
        ExpPreviewSponsorBtn.Click += (_, _) => ShowSponsorPanel();
        SponsorBtn.Click += (_, _) => ShowSponsorPanel();
        SponsorCloseBtn.Click += (_, _) => SponsorPanel.IsVisible = false;

        // 拖动进度条跳转：只有“用户拖动”（与当前播放位置差 >0.8s）才触发 Seek
        ProgressSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || _updatingSlider) return;
            if (_player == null || _track == null) return;

            var target = TimeSpan.FromSeconds(ProgressSlider.Value);
            if (Math.Abs((target - _player.Position).TotalSeconds) > 0.8)
            {
                _player.Seek(target);
                RenderFrame(0.016);
            }
        };
    }

    // ------------------------------------------------------------------ 打开音频 / 播放

    private async void OpenAudio_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择歌曲（可多选建立播放列表）",
                AllowMultiple = true,
                FileTypeFilter = new[] { AudioType }
            });
            if (files.Count == 0) return;

            foreach (var previousFile in _playlist)
                previousFile.Dispose();
            _playlist.Clear();
            _playlist.AddRange(files);
            await LoadPlaylistTrackAsync(0);
        }
        catch (Exception ex)
        {
            SetStatus("打开失败：" + ex.Message);
        }
    }

    private async void ScanAudioFolder_Click(object? sender, RoutedEventArgs e)
    {
        var foundFiles = new List<IStorageFile>();
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;
            if (!top.StorageProvider.CanPickFolder)
            {
                SetStatus("当前平台不支持选择文件夹");
                return;
            }

            var folders = await top.StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions
                {
                    Title = "选择要扫描的音乐文件夹",
                    AllowMultiple = true
                });
            if (folders.Count == 0) return;

            SetStatus("正在扫描所选文件夹…");
            foreach (var folder in folders)
            {
                try
                {
                    await CollectAudioFilesAsync(folder, foundFiles);
                }
                finally
                {
                    folder.Dispose();
                }
            }

            var existingPaths = new HashSet<string>(
                _playlist.Select(file => file.Path?.AbsoluteUri ?? file.Name),
                StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var file in foundFiles.OrderBy(
                         item => item.Path?.AbsoluteUri ?? item.Name,
                         StringComparer.OrdinalIgnoreCase))
            {
                string path = file.Path?.AbsoluteUri ?? file.Name;
                if (existingPaths.Add(path))
                {
                    _playlist.Add(file);
                    added++;
                }
                else
                {
                    file.Dispose();
                }
            }

            if (added == 0)
            {
                SetStatus("所选文件夹中没有新的可扫描音频文件");
                return;
            }

            QueueText.Text = $"播放列表  {Math.Max(1, _playlistIndex + 1)} / {_playlist.Count}";
            if (_track == null)
            {
                _playlistIndex = 0;
                await LoadPlaylistTrackAsync(_playlistIndex);
            }
            SetStatus($"扫描完成，新增 {added} 首音频");
        }
        catch (Exception ex)
        {
            foreach (var file in foundFiles)
            {
                if (!_playlist.Contains(file))
                    file.Dispose();
            }
            SetStatus("扫描音频文件失败：" + ex.Message);
        }
    }

    private static async Task CollectAudioFilesAsync(
        IStorageFolder folder,
        List<IStorageFile> results)
    {
        await foreach (var item in folder.GetItemsAsync())
        {
            if (item is IStorageFile file)
            {
                string extension = Path.GetExtension(file.Name);
                if (ScannableAudioExtensions.Contains(extension) &&
                    !(OperatingSystem.IsWindows() &&
                      extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(file);
                }
                else
                {
                    file.Dispose();
                }
            }
            else if (item is IStorageFolder childFolder)
            {
                try
                {
                    await CollectAudioFilesAsync(childFolder, results);
                }
                finally
                {
                    childFolder.Dispose();
                }
            }
            else
            {
                item.Dispose();
            }
        }
    }

    private async Task LoadPlaylistTrackAsync(int index)
    {
        if (index < 0 || index >= _playlist.Count) return;
        var file = _playlist[index];
        SetStatus("正在读取…");

        // Windows：能拿到真实路径；Android：只有 content:// 地址，先复制到缓存目录再用
        string? path = file.TryGetLocalPath();
        path ??= await CopyToAudioCacheAsync(file);

        var track = await _localAudio.ResolveAsync(path)
                    ?? throw new InvalidOperationException("无法读取音频信息");

        _player ??= CreatePlayer();
        _player.Load(path);
        ApplyAudioEqualizerToPlayer();
        ConfigureSpectrum();
        RefreshTimer();
        _activeAudioCachePath = IsAudioCachePath(path) ? path : null;
        CleanAudioCache(_activeAudioCachePath);
        _playlistIndex = index;

        if (track.Duration <= TimeSpan.Zero)
            track = track with { Duration = _player.Duration };

        _track = track;
        ApplyTrackToUi(track);
        QueueText.Text = $"播放列表  {index + 1} / {_playlist.Count}";

        _lines = await _experimental.ResolveLyricsAsync(track, true);
        PushLyricsToPanels();

        _player.Play();
        UpdatePlayButton();
        RefreshTimer();
        RenderFrame(0.016);
        SetStatus(string.Empty);
    }

    private IAudioPlayer CreatePlayer()
    {
        var p = App.PlayerFactory();
        p.Ended += OnPlayerEnded;
        return p;
    }

    private void OnPlayerEnded(object? sender, EventArgs e)
    {
        // 可能在音频线程触发，切回 UI 线程处理
        Dispatcher.UIThread.Post(() =>
        {
            if (_player == null || !ReferenceEquals(sender, _player)) return;
            if (_playlist.Count > 1)
            {
                _ = PlayEndedQueueTrackAsync((_playlistIndex + 1) % _playlist.Count);
                return;
            }

            _player.Pause();
            _player.Seek(TimeSpan.Zero);
            UpdatePlayButton();
            RefreshTimer();
            RenderFrame(0.016);
        });
    }

    private async Task PlayEndedQueueTrackAsync(int index)
    {
        try
        {
            await LoadPlaylistTrackAsync(index);
        }
        catch (Exception ex)
        {
            SetStatus("切换下一首失败：" + ex.Message);
            _player?.Pause();
            UpdatePlayButton();
            RefreshTimer();
        }
    }

    private async void NavigatePlaylistAsync(int offset)
    {
        if (_playlist.Count == 0 || _playlistIndex < 0)
        {
            SetStatus("请先打开歌曲或多选音频建立播放列表");
            return;
        }

        if (_playlist.Count == 1)
        {
            _player?.Seek(TimeSpan.Zero);
            _player?.Play();
            UpdatePlayButton();
            RefreshTimer();
            RenderFrame(0.016);
            return;
        }

        int nextIndex = (_playlistIndex + offset + _playlist.Count) % _playlist.Count;
        try
        {
            await LoadPlaylistTrackAsync(nextIndex);
        }
        catch (Exception ex)
        {
            _player?.Pause();
            UpdatePlayButton();
            RefreshTimer();
            SetStatus("切歌失败：" + ex.Message);
        }
    }

    private void PlayPause_Click(object? sender, RoutedEventArgs e)
    {
        if (_player == null || _track == null)
        {
            SetStatus("请先点“打开音频”");
            return;
        }

        if (_player.IsPlaying) _player.Pause();
        else _player.Play();

        UpdatePlayButton();
        RefreshTimer();
        RenderFrame(0.016);
    }

    private void UpdatePlayButton()
    {
        bool isPlaying = _player?.IsPlaying == true;
        UpdatePlaybackGlyphs(isPlaying);
        ToolTip.SetTip(PlayPauseBtn, isPlaying ? "暂停" : "播放");
        PreviousTrackBtn.IsEnabled = _playlist.Count > 0;
        NextTrackBtn.IsEnabled = _playlist.Count > 0;
    }

    private void SeekBy(double seconds)
    {
        if (_player == null || _track == null) return;

        double target = Math.Clamp(
            (_player.Position + TimeSpan.FromSeconds(seconds)).TotalSeconds,
            0,
            _player.Duration.TotalSeconds);
        _player.Seek(TimeSpan.FromSeconds(target));
        RenderFrame(0.016);
    }

    private void ToggleControls()
    {
        _controlsVisible = !_controlsVisible;
        if (_controlsVisible)
            _playbackControlsVisible = true;
        GearMenuActions.IsVisible = _controlsVisible;
        SponsorBtn.IsVisible = _controlsVisible && _settings.SponsorVisible;
        ToggleControlsBtn.Content = _controlsVisible ? "隐藏按钮" : "显示按钮";
        GearMenuPanel.IsVisible = false;
        UpdateLyricsLayout(true);
    }

    private void TogglePlaybackControls()
    {
        _playbackControlsVisible = !_playbackControlsVisible;
        UpdateLyricsLayout(true);
    }

    private void ToggleLyrics()
    {
        _lyricsVisible = !_lyricsVisible;
        UpdateLyricsLayout(true);
    }

    private void UpdateLyricsLayout(bool animatePlaybackMovement = false)
    {
        Point? previousPosition = animatePlaybackMovement && PlaybackControls.IsVisible
            ? PlaybackControls.TranslatePoint(new Point(0, 0), PlayerDetailsPanel)
            : null;

        LyricsHost.IsVisible = _lyricsVisible;
        CenterContent.RowDefinitions = _lyricsVisible
            ? new RowDefinitions("*,Auto")
            : new RowDefinitions("Auto,*");
        PlaybackControls.IsVisible = _controlsVisible && _playbackControlsVisible;
        BottomControlsPanel.IsVisible = _controlsVisible;
        LyricActionButtons.IsVisible = _controlsVisible;
        InlineLyric.SetExpandedMode(!_controlsVisible);
        ToggleLyricsBtn.Content = _lyricsVisible ? "词" : "词×";
        ToolTip.SetTip(ToggleLyricsBtn, _lyricsVisible ? "隐藏歌词" : "显示歌词");
        ToolTip.SetTip(
            TogglePlaybackControlsBtn,
            _playbackControlsVisible ? "隐藏时间轴和播放按钮" : "显示时间轴和播放按钮");

        if (previousPosition is { } position && PlaybackControls.IsVisible)
            AnimatePlaybackControlsFrom(position);

        PlayerDetailsPanel.InvalidateMeasure();
        RefreshTimer();
        RenderFrame(0.016);
    }

    private void AnimatePlaybackControlsFrom(Point previousPosition)
    {
        EventHandler? onLayoutUpdated = null;
        onLayoutUpdated = (_, _) =>
        {
            PlayerDetailsPanel.LayoutUpdated -= onLayoutUpdated;
            if (!PlaybackControls.IsVisible) return;

            var currentPosition = PlaybackControls.TranslatePoint(
                new Point(0, 0),
                PlayerDetailsPanel);
            if (currentPosition is not { } current) return;

            double offset = previousPosition.Y - current.Y;
            if (Math.Abs(offset) < 1) return;

            var transitions = _playbackControlsTransform.Transitions;
            _playbackControlsTransform.Transitions = null;
            _playbackControlsTransform.Y = offset;
            _playbackControlsTransform.Transitions = transitions;
            _playbackControlsTransform.Y = 0;
        };
        PlayerDetailsPanel.LayoutUpdated += onLayoutUpdated;
    }

    private void SeekToPosition(TimeSpan position)
    {
        if (_player == null || _track == null) return;

        double duration = _player.Duration.TotalSeconds;
        if (duration <= 0) duration = _track.Duration.TotalSeconds;
        var target = TimeSpan.FromSeconds(Math.Clamp(position.TotalSeconds, 0, duration));

        _player.Seek(target);
        if (!_player.IsPlaying) _player.Play();

        UpdatePlayButton();
        RefreshTimer();
        RenderFrame(0.016);
    }

    private void OpenLyricSettings()
    {
        LyricFontSizeSlider.Value = _settings.LyricFontSize;
        LyricFontSizeText.Text = $"{_settings.LyricFontSize:0} px";
        SelectComboByTag(LyricFontCombo, _settings.LyricFontFamily);
        AutoLyricColorCheck.IsChecked = _settings.LyricAutoColor;
        LyricBounceCheck.IsChecked = _settings.LyricBounceEnabled;
        PlayerButtonSizeSlider.Value = _settings.PlayerButtonSize;
        PlayerButtonSizeText.Text = $"{_settings.PlayerButtonSize:0} px";
        PlayerIconSizeSlider.Value = _settings.PlayerIconSize;
        PlayerIconSizeText.Text = $"{_settings.PlayerIconSize:0} px";
        SelectComboByTag(PlayerControlPresetCombo, _settings.PlayerControlPreset);
        PlayerIconColorInput.Text = _settings.PlayerIconColor;
        ProgressThicknessSlider.Value = _settings.ProgressThickness;
        ProgressThicknessText.Text = $"{_settings.ProgressThickness:0} px";
        ProgressColorInput.Text = _settings.ProgressColor;
        LyricBounceIntensitySlider.Value = _settings.LyricBounceIntensity * 100;
        LyricBounceIntensityText.Text = $"{LyricBounceIntensitySlider.Value:0}%";
        if (Color.TryParse(_settings.LyricCustomColor, out var color))
            SetColorControls(color);
        LyricSettingsPanel.IsVisible = true;
    }

    private void SaveLyricSettings()
    {
        if (!Color.TryParse(LyricColorInput.Text, out var selectedColor))
        {
            SetStatus("颜色格式无效，请输入 #RRGGBB 或 #AARRGGBB");
            return;
        }
        if (!Color.TryParse(PlayerIconColorInput.Text, out var iconColor) ||
            !Color.TryParse(ProgressColorInput.Text, out var progressColor))
        {
            SetStatus("图标或时间轴颜色格式无效，请输入 #RRGGBB 或 #AARRGGBB");
            return;
        }

        _settings.LyricFontSize = LyricFontSizeSlider.Value;
        _settings.LyricFontFamily =
            (LyricFontCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Default";
        _settings.LyricAutoColor = AutoLyricColorCheck.IsChecked == true;
        _settings.LyricBounceEnabled = LyricBounceCheck.IsChecked == true;
        _settings.LyricCustomColor = selectedColor.ToString();
        _settings.LyricBounceIntensity = LyricBounceIntensitySlider.Value / 100;
        _settings.PlayerButtonSize = PlayerButtonSizeSlider.Value;
        _settings.PlayerIconSize = PlayerIconSizeSlider.Value;
        _settings.PlayerControlPreset =
            (PlayerControlPresetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Glass";
        _settings.PlayerIconColor = iconColor.ToString();
        _settings.ProgressThickness = ProgressThicknessSlider.Value;
        _settings.ProgressColor = progressColor.ToString();
        _settings.Save();
        UpdateLyricAppearance();
        ApplyControlAppearance();
        LyricSettingsPanel.IsVisible = false;
        SetStatus("显示设置已应用");
    }

    private void CloseLyricSettings()
    {
        LyricSettingsPanel.IsVisible = false;
    }

    private void ColorSlider_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RangeBase.ValueProperty && !_updatingColorControls)
            UpdateColorFromSliders();
    }

    private void UpdateColorFromSliders()
    {
        var color = Color.FromRgb(
            (byte)LyricRedSlider.Value,
            (byte)LyricGreenSlider.Value,
            (byte)LyricBlueSlider.Value);
        SetColorControls(color);
    }

    private void SetColorControls(Color color)
    {
        _updatingColorControls = true;
        LyricRedSlider.Value = color.R;
        LyricGreenSlider.Value = color.G;
        LyricBlueSlider.Value = color.B;
        LyricColorInput.Text = color.ToString();
        LyricColorPreview.Background = new SolidColorBrush(color);
        _updatingColorControls = false;
    }

    private void UpdateLyricAppearance()
    {
        Color albumColor = default;
        Color lyricAccentColor = default;
        bool hasAlbumColor = _coverBitmap != null &&
                             TryGetAlbumColors(_coverBitmap, out albumColor, out lyricAccentColor);
        _activeAlbumColor = hasAlbumColor
            ? albumColor
            : Color.Parse("#FF1C1E24");

        if (!_settings.LyricAutoColor || !hasAlbumColor)
        {
            if (!Color.TryParse(_settings.LyricCustomColor, out _activeLyricColor))
                _activeLyricColor = Color.Parse("#FF72C7FF");
        }
        else
        {
            _activeLyricColor = lyricAccentColor;
        }

        InlineLyric.SetFontSizes(_settings.LyricFontSize, _settings.LyricFontSize * 0.55);
        InlineLyric.SetFontFamily(_settings.LyricFontFamily);
        InlineLyric.SetBounceEnabled(_settings.LyricBounceEnabled);
        InlineLyric.SetBounceIntensity(_settings.LyricBounceIntensity);
        InlineLyric.ApplyStyle(_activeLyricColor);
        _overlay?.ApplyStyle(
            _activeLyricColor,
            _settings.LyricFontSize,
            _settings.LyricFontFamily,
            _settings.LyricBounceEnabled,
            _settings.LyricBounceIntensity);
        UpdateSpectrumAppearance();
    }

    private void ConfigureSpectrum()
    {
        bool enabled = OperatingSystem.IsWindows() && _settings.EnableAudioSpectrum;
        var source = _player as IAudioSpectrumSource;
        source?.SetSpectrumEnabled(false);

        _spectrumSource = enabled ? source : null;
        _smartLyricAi.EnergyAnalyzer = enabled ? _player as IAudioEnergyAnalyzer : null;
        if (_spectrumSource == null)
        {
            SpectrumCanvas.IsVisible = false;
            SpectrumCanvas.Children.Clear();
            _spectrumBars.Clear();
            _spectrumValues = null;
            _spectrumBrush = null;
            return;
        }

        SpectrumCanvas.IsVisible = true;
        _spectrumValues ??= new float[IAudioSpectrumSource.BandCount];
        if (_spectrumBars.Count == 0)
        {
            for (int i = 0; i < IAudioSpectrumSource.BandCount; i++)
            {
                var bar = new Border
                {
                    CornerRadius = new CornerRadius(2),
                    IsHitTestVisible = false
                };
                _spectrumBars.Add(bar);
                SpectrumCanvas.Children.Add(bar);
            }
        }

        UpdateSpectrumAppearance();
        RefreshTimer();
    }

    private void UpdateSpectrumAppearance()
    {
        if (_spectrumBars.Count == 0) return;

        _spectrumBrush = new SolidColorBrush(Color.FromArgb(
            0x70,
            _activeLyricColor.R,
            _activeLyricColor.G,
            _activeLyricColor.B));
        foreach (var bar in _spectrumBars)
            bar.Background = _spectrumBrush;
    }

    private void UpdateSpectrumFrame()
    {
        if (_spectrumSource == null || _spectrumValues == null ||
            _spectrumSource.TryGetSpectrum(_spectrumValues) != true)
        {
            foreach (var bar in _spectrumBars)
                bar.Height = 0;
            return;
        }

        double canvasWidth = SpectrumCanvas.Bounds.Width;
        double canvasHeight = SpectrumCanvas.Bounds.Height;
        if (canvasWidth <= 0 || canvasHeight <= 0) return;

        double step = canvasWidth / _spectrumBars.Count;
        double barWidth = Math.Max(1, step * 0.68);
        for (int i = 0; i < _spectrumBars.Count; i++)
        {
            double height = 2 + Math.Clamp(_spectrumValues[i], 0, 1) * (canvasHeight - 2);
            var bar = _spectrumBars[i];
            bar.Width = barWidth;
            bar.Height = height;
            Canvas.SetLeft(bar, i * step + (step - barWidth) / 2);
            Canvas.SetTop(bar, (canvasHeight - height) / 2);
        }
    }

    private void ApplyControlAppearance()
    {
        if (!Color.TryParse(_settings.PlayerIconColor, out var iconColor))
            iconColor = Color.Parse("#FFF4F6F8");
        if (!Color.TryParse(_settings.ProgressColor, out var progressColor))
            progressColor = Color.Parse("#FF168BFF");

        double buttonSize = Math.Clamp(_settings.PlayerButtonSize, 40, 64);
        double iconSize = Math.Clamp(_settings.PlayerIconSize, 14, 32);
        double cornerRadius = _settings.PlayerControlPreset switch
        {
            "Circle" => buttonSize / 2,
            "Square" => 5,
            _ => 14
        };

        var buttons = new[]
        {
            PreviousTrackBtn, BackTenBtn, PlayPauseBtn, ForwardTenBtn, NextTrackBtn
        };
        double[] widths =
        {
            buttonSize, buttonSize * 1.8, buttonSize * 1.2, buttonSize * 1.8, buttonSize
        };

        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].Width = widths[i];
            buttons[i].MinWidth = widths[i];
            buttons[i].MinHeight = buttonSize;
            buttons[i].FontSize = i == 2 ? iconSize + 2 : iconSize;
            buttons[i].CornerRadius = new CornerRadius(cornerRadius);
            buttons[i].Foreground = new SolidColorBrush(iconColor);
        }

        ProgressSlider.Foreground = new SolidColorBrush(progressColor);
        double thickness = Math.Clamp(_settings.ProgressThickness, 2, 8);
        ProgressSlider.Resources["SliderTrackThemeHeight"] = thickness;
        ProgressSlider.Height = 44;
        ProgressSlider.MinHeight = 44;

        var actionBrush = new SolidColorBrush(iconColor);
        TogglePlaybackControlsBtn.Foreground = actionBrush;
        ToggleLyricsBtn.Foreground = actionBrush;
        LyricSettingsBtn.Foreground = actionBrush;
        ToggleOverlayBtn.Foreground = actionBrush;

        UpdatePlaybackGlyphs(_player?.IsPlaying == true);
    }

    private void UpdatePlaybackGlyphs(bool isPlaying)
    {
        string preset = _settings.PlayerControlPreset;
        if (preset == "Circle")
        {
            PreviousTrackBtn.Content = "⏮";
            BackTenBtn.Content = "↶ 10";
            PlayPauseBtn.Content = isPlaying ? "⏸" : "▶";
            ForwardTenBtn.Content = "10 ↷";
            NextTrackBtn.Content = "⏭";
        }
        else if (preset == "Square")
        {
            PreviousTrackBtn.Content = "◁|";
            BackTenBtn.Content = "⟲ 10";
            PlayPauseBtn.Content = isPlaying ? "Ⅱ" : "▶";
            ForwardTenBtn.Content = "10 ⟳";
            NextTrackBtn.Content = "|▷";
        }
        else
        {
            PreviousTrackBtn.Content = "|◀";
            BackTenBtn.Content = "↶ 10";
            PlayPauseBtn.Content = isPlaying ? "Ⅱ" : "▶";
            ForwardTenBtn.Content = "10 ↷";
            NextTrackBtn.Content = "▶|";
        }
    }

    private static bool TryGetAlbumColors(
        Bitmap bitmap,
        out Color albumColor,
        out Color lyricAccentColor)
    {
        using var sample = bitmap.CreateScaledBitmap(
            new PixelSize(1, 1),
            BitmapInterpolationMode.HighQuality);
        using var pixel = new WriteableBitmap(
            new PixelSize(1, 1),
            new Vector(96, 96),
            PixelFormat.Rgba8888,
            AlphaFormat.Unpremul);
        using var framebuffer = pixel.Lock();
        sample.CopyPixels(framebuffer, AlphaFormat.Unpremul);

        var rgba = new byte[4];
        Marshal.Copy(framebuffer.Address, rgba, 0, rgba.Length);
        if (rgba[3] < 16)
        {
            albumColor = default;
            lyricAccentColor = default;
            return false;
        }

        const double albumBackgroundBrightness = 0.28;
        albumColor = Color.FromArgb(
            255,
            (byte)(rgba[0] * albumBackgroundBrightness),
            (byte)(rgba[1] * albumBackgroundBrightness),
            (byte)(rgba[2] * albumBackgroundBrightness));
        double luminance = (rgba[0] * 0.299 + rgba[1] * 0.587 + rgba[2] * 0.114) / 255;
        double adjustment = luminance < 0.38 ? 0.65 : luminance > 0.82 ? 0.65 : 1;
        double lift = luminance < 0.38 ? 95 : 0;
        lyricAccentColor = Color.FromArgb(
            255,
            (byte)Math.Clamp(rgba[0] * adjustment + lift, 0, 255),
            (byte)Math.Clamp(rgba[1] * adjustment + lift, 0, 255),
            (byte)Math.Clamp(rgba[2] * adjustment + lift, 0, 255));
        return true;
    }

    private void UpdatePlayerLayout()
    {
        double width = PlayerLayout.Bounds.Width;
        if (width <= 0) return;

        bool compact = width < 760;
        if (compact)
        {
            PlayerLayout.MinHeight = 620;
            PlayerLayout.ColumnDefinitions = new ColumnDefinitions("*");
            PlayerLayout.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetColumn(TrackPanel, 0);
            Grid.SetRow(TrackPanel, 0);
            Grid.SetColumn(PlayerDetailsPanel, 0);
            Grid.SetRow(PlayerDetailsPanel, 1);

            double coverSize = Math.Clamp(width * 0.62, 170, 300);
            CoverBorder.Width = coverSize;
            CoverBorder.Height = coverSize;
            TrackInfoPanel.Width = coverSize;
            TrackPanel.Margin = new Thickness(8, 8, 8, 16);
            PlayerDetailsPanel.Margin = new Thickness(8, 8, 8, 16);
            TitleText.TextAlignment = TextAlignment.Center;
            ArtistText.TextAlignment = TextAlignment.Center;
            QueueText.TextAlignment = TextAlignment.Center;
        }
        else
        {
            PlayerLayout.MinHeight = Math.Max(540, MainScrollViewer.Bounds.Height);
            PlayerLayout.ColumnDefinitions = new ColumnDefinitions("*,*");
            PlayerLayout.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(TrackPanel, 0);
            Grid.SetRow(TrackPanel, 0);
            Grid.SetColumn(PlayerDetailsPanel, 1);
            Grid.SetRow(PlayerDetailsPanel, 0);

            double coverSize = Math.Clamp(
                Math.Min(MainScrollViewer.Bounds.Height * 0.68, width * 0.38),
                220,
                380);
            CoverBorder.Width = coverSize;
            CoverBorder.Height = coverSize;
            TrackInfoPanel.Width = coverSize;
            TrackPanel.Margin = new Thickness(12, 8, 12, 8);
            PlayerDetailsPanel.Margin = new Thickness(28, 12, 12, 12);
            TitleText.TextAlignment = TextAlignment.Left;
            ArtistText.TextAlignment = TextAlignment.Left;
            QueueText.TextAlignment = TextAlignment.Left;
        }
    }

    // ------------------------------------------------------------------ 渲染循环

    private void OnTick(object? sender, EventArgs e)
    {
        if (_player == null || !_player.IsPlaying)
        {
            RefreshTimer();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds;
        _lastTick = now;
        RenderFrame(dt);
    }

    private void RenderFrame(double dt)
    {
        if (_player == null) return;

        var pos = _player.Position;
        UpdateSlider(pos);
        UpdateSpectrumFrame();

        if (_lines.Count == 0) return;

        // 歌词弹跳仍使用模拟节奏；真实 FFT 仅作为进度条视觉叠加。
        _phase += dt * 7.5;
        double beat = Math.Pow(Math.Max(0, Math.Sin(_phase)), 4);
        if (_experimental.EnableExtraBouncePhysics)
            beat = Math.Min(1.0, beat * 1.6);

        if (!_renderSuspended && LyricsHost.IsVisible && _lyricsVisible)
            InlineLyric.Tick(pos, dt, beat);
        if (_overlay?.IsVisible == true)
            _overlay.Lyric.Tick(pos, dt, beat);
    }

    private void UpdateSlider(TimeSpan pos)
    {
        _updatingSlider = true;
        ProgressSlider.Value = Math.Min(pos.TotalSeconds, ProgressSlider.Maximum);
        _updatingSlider = false;
        TimeCurText.Text = Fmt(pos);
    }

    private static string Fmt(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:D2}";

    // ------------------------------------------------------------------ 曲目 / 歌词 / 封面

    private void ApplyTrackToUi(TrackInfo track)
    {
        TitleText.Text = track.Title;
        ArtistText.Text = $"{track.Artist} · {track.Album}";

        _updatingSlider = true;
        ProgressSlider.Maximum = Math.Max(1, track.Duration.TotalSeconds);
        ProgressSlider.Value = 0;
        _updatingSlider = false;
        TimeCurText.Text = "0:00";
        TimeTotalText.Text = Fmt(track.Duration);

        CoverImage.Source = null;
        _coverBitmap?.Dispose();
        _coverBitmap = null;
        if (track.CoverBytes is { Length: > 0 })
        {
            try
            {
                _coverBitmap = new Bitmap(new MemoryStream(track.CoverBytes));
                CoverImage.Source = _coverBitmap;
            }
            catch
            {
                // 封面格式异常时忽略，显示默认的 ♪
            }
        }

        UpdateLyricAppearance();
        ApplyVisualMode();
    }

    private void PushLyricsToPanels()
    {
        InlineLyric.SetLyrics(_lines);
        _overlay?.Lyric.SetLyrics(_lines);
    }

    private async void PickLyric_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_track == null)
            {
                SetStatus("请先打开一首音频，再选歌词文件");
                return;
            }

            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择歌词文件（.lrc / .txt）",
                AllowMultiple = false,
                FileTypeFilter = new[] { LyricType }
            });
            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            string text = TextFileDecoder.Decode(ms.ToArray());

            ConfigureSpectrum();
            var lines = await _experimental.ResolveFromTextAsync(text, _track);
            if (lines.Count == 0)
            {
                SetStatus("没能解析出歌词。纯文本歌词（无时间轴）请先在“⋯ 扩展”里开启小型 AI 歌词识别。");
                return;
            }

            _lines = lines;
            PushLyricsToPanels();
            RenderFrame(0.016);
            SetStatus("已载入歌词");
        }
        catch (Exception ex)
        {
            SetStatus("读取歌词失败：" + ex.Message);
        }
    }

    private async Task ReloadLyricsAsync()
    {
        if (_track == null) return;
        ConfigureSpectrum();
        _lines = await _experimental.ResolveLyricsAsync(_track, true);
        PushLyricsToPanels();
        RenderFrame(0.016);
    }

    // ------------------------------------------------------------------ 悬浮歌词窗（仅电脑）

    private void ToggleOverlay_Click(object? sender, RoutedEventArgs e)
    {
        if (_overlay == null)
        {
            _overlay = new LyricOverlayWindow();
            _overlay.Lyric.ModuleId = "view.lyric_overlay";
            _overlay.Lyric.SeekRequested += SeekToPosition;
            _overlay.TransparencySetupFailed += () =>
                SetStatus("Windows 未能清除桌面歌词窗口的系统背板，请检查系统透明效果设置。");
            _overlay.InputSetupFailed += () =>
                SetStatus("无法切换桌面歌词锁定状态，请检查 Windows 窗口输入设置。");
            _overlay.LockHotKeySetupFailed += () =>
                SetStatus("全局快捷键 Ctrl+Alt+L 不可用，仍可使用悬浮窗上的锁形按钮。");
            _overlay.SettingsRequested += OpenOverlayLyricSettings;
            _lifecycle.Register(_overlay.Lyric);
            _overlay.Closed += (_, _) =>
            {
                _overlay = null;
                ApplyVisualMode();
                RefreshTimer();
            };
        }

        if (_overlay.IsVisible)
        {
            _overlay.Hide();
        }
        else
        {
            _overlay.ApplyStyle(
                _activeLyricColor,
                _settings.LyricFontSize,
                _settings.LyricFontFamily,
                _settings.LyricBounceEnabled,
                _settings.LyricBounceIntensity);
            _overlay.Lyric.SetLyrics(_lines);
            _overlay.Show();
        }

        ApplyVisualMode();
        RefreshTimer();
        if (_overlay?.IsVisible == true && _player?.IsPlaying == true)
            _lifecycle.WakeUp(_overlay.Lyric.ModuleId);
        RenderFrame(0.016);
    }

    private void OpenOverlayLyricSettings()
    {
        OpenLyricSettings();
        if (TopLevel.GetTopLevel(this) is Window window)
            window.Activate();
    }

    // ------------------------------------------------------------------ 外观

    private void LoadSettingsToUi()
    {
        _loadingUi = true;
        if (!SelectComboByTag(BackdropCombo, _settings.Backdrop.ToString()))
            SelectComboByTag(BackdropCombo, nameof(BackdropMode.MicaLike));
        SponsorBtn.IsVisible = _controlsVisible && _settings.SponsorVisible;
        LoadBackgroundImage();
        _loadingUi = false;
    }

    private void RemoveBackdropOption(BackdropMode mode)
    {
        var option = BackdropCombo.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag as string == mode.ToString());
        if (option != null)
            BackdropCombo.Items.Remove(option);
    }

    private static bool SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var o in combo.Items)
        {
            if (o is ComboBoxItem item && item.Tag is string t && t == tag)
            {
                combo.SelectedItem = item;
                return true;
            }
        }

        return false;
    }

    private void BackdropCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        if (BackdropCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag &&
            Enum.TryParse<BackdropMode>(tag, out var parsed))
        {
            _settings.Backdrop = parsed;

            // 全透明模式默认黑字（可随时手动改回白字）；离开全透明则回到白字
            var wantText = parsed == BackdropMode.Transparent ? LyricTextColorMode.Black : LyricTextColorMode.White;
            if (_settings.TextColor != wantText)
                _settings.TextColor = wantText;

            _settings.Save();
            ApplyVisualMode();
        }
    }

    private async void PickBg_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择背景图",
                AllowMultiple = false,
                FileTypeFilter = new[] { ImageType }
            });
            if (files.Count == 0) return;

            string ext = Path.GetExtension(files[0].Name);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
            string dest = Path.Combine(AppSettings.DataDirectory, "background" + ext.ToLowerInvariant());

            await using (var src = await files[0].OpenReadAsync())
            await using (var dst = File.Create(dest))
            {
                await src.CopyToAsync(dst);
            }

            _settings.BackgroundImagePath = dest;
            _settings.Backdrop = BackdropMode.CustomImage;
            _settings.Save();

            LoadBackgroundImage();
            _loadingUi = true;
            SelectComboByTag(BackdropCombo, nameof(BackdropMode.CustomImage));
            _loadingUi = false;
            ApplyVisualMode();
        }
        catch (Exception ex)
        {
            SetStatus("设置背景失败：" + ex.Message);
        }
    }

    private void LoadBackgroundImage()
    {
        _backgroundBitmap?.Dispose();
        _backgroundBitmap = null;

        string? p = _settings.BackgroundImagePath;
        if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
        {
            try
            {
                _backgroundBitmap = new Bitmap(p);
            }
            catch (Exception ex)
            {
                SetStatus("背景图读取失败：" + ex.Message);
            }
        }
    }

    private void ApplyVisualMode()
    {
        bool android = OperatingSystem.IsAndroid();
        var mode = _settings.Backdrop;

        switch (mode)
        {
            case BackdropMode.CustomImage:
                RootGrid.Background = _backgroundBitmap == null
                    ? new SolidColorBrush(Color.Parse("#FF15161A"))
                    : new ImageBrush
                    {
                        Source = _backgroundBitmap,
                        Stretch = Stretch.UniformToFill
                    };
                BgOverlay.IsVisible = true;
                break;

            case BackdropMode.Transparent:
                RootGrid.Background = Brushes.Transparent;
                BgOverlay.IsVisible = false;
                break;

            case BackdropMode.AlbumColor:
                RootGrid.Background = new SolidColorBrush(_activeAlbumColor);
                BgOverlay.IsVisible = false;
                break;

            case BackdropMode.MicaLike:
            case BackdropMode.AcrylicBlur:
                // Windows 上保持内容层透明，让系统材质透出；其他平台使用不透明深色兜底。
                RootGrid.Background = android
                    ? new SolidColorBrush(Color.Parse("#FF1C1E24"))
                    : Brushes.Transparent;
                BgOverlay.IsVisible = false;
                break;

            default:
                RootGrid.Background = new SolidColorBrush(Color.Parse("#FF1C1E24"));
                BgOverlay.IsVisible = false;
                break;
        }

        if (OperatingSystem.IsWindows() && TopLevel.GetTopLevel(this) is { } top)
        {
            bool needsSystemMaterial = mode is BackdropMode.MicaLike
                or BackdropMode.AcrylicBlur
                or BackdropMode.Transparent;
            top.TransparencyBackgroundFallback = needsSystemMaterial
                ? Brushes.Transparent
                : RootGrid.Background;
            top.TransparencyLevelHint = GetTransparencyLevelHints(mode);
            UpdateTransparencyStatus(top);
        }

        var fg = mode switch
        {
            BackdropMode.Transparent => Brushes.Black,
            BackdropMode.AlbumColor => GetContrastingForeground(_activeAlbumColor),
            _ => _settings.TextColor == LyricTextColorMode.Black ? Brushes.Black : Brushes.White
        };
        TitleText.Foreground = fg;
        ArtistText.Foreground = fg;
        TimeCurText.Foreground = fg;
        TimeTotalText.Foreground = fg;
        StatusText.Foreground = fg;

        _overlay?.ApplyStyle(
            _activeLyricColor,
            _settings.LyricFontSize,
            _settings.LyricFontFamily,
            _settings.LyricBounceEnabled,
            _settings.LyricBounceIntensity);
    }

    private static WindowTransparencyLevel[] GetTransparencyLevelHints(BackdropMode mode)
    {
        return mode switch
        {
            BackdropMode.Transparent => new[] { WindowTransparencyLevel.Transparent },
            BackdropMode.AcrylicBlur => new[]
            {
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur
            },
            BackdropMode.MicaLike when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) => new[]
            {
                WindowTransparencyLevel.Mica,
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur
            },
            BackdropMode.MicaLike => new[]
            {
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur
            },
            _ => new[] { WindowTransparencyLevel.None }
        };
    }

    private void UpdateTransparencyStatus(TopLevel top)
    {
        if (top is Window window && !window.IsVisible)
            return;

        WindowTransparencyLevel actual = top.ActualTransparencyLevel;
        string? warning = _settings.Backdrop switch
        {
            BackdropMode.MicaLike when actual == WindowTransparencyLevel.Mica => null,
            BackdropMode.MicaLike when actual == WindowTransparencyLevel.AcrylicBlur
                || actual == WindowTransparencyLevel.Blur =>
                $"Mica 不可用，当前系统材质已回退为 {actual}。",
            BackdropMode.MicaLike =>
                "当前系统未提供 Mica/Acrylic/Blur 材质；内容背景保持透明。",
            BackdropMode.AcrylicBlur when actual == WindowTransparencyLevel.AcrylicBlur => null,
            BackdropMode.AcrylicBlur when actual == WindowTransparencyLevel.Blur =>
                "Acrylic 不可用，当前系统材质已回退为 Blur。",
            BackdropMode.AcrylicBlur =>
                "当前系统未提供 Acrylic/Blur 材质；内容背景保持透明。",
            BackdropMode.Transparent when actual == WindowTransparencyLevel.Transparent => null,
            BackdropMode.Transparent =>
                "当前系统未能提供全透明效果；未使用不透明背景覆盖。",
            _ => null
        };

        if (warning == _transparencyWarning)
            return;

        if (_transparencyWarning != null && StatusText.Text == _transparencyWarning)
            SetStatus(string.Empty);
        _transparencyWarning = warning;
        if (warning != null)
            SetStatus(warning);
    }

    private static IBrush GetContrastingForeground(Color background)
    {
        double luminance =
            (background.R * 0.299 + background.G * 0.587 + background.B * 0.114) / 255;
        return luminance > 0.52 ? Brushes.Black : Brushes.White;
    }

    // ------------------------------------------------------------------ 实验性扩展 / 赞赏

    private void OpenExperimentalPanel()
    {
        OnlineLyricsCheck.IsChecked = _settings.EnableOnlineLyrics;
        ExternalAudioCheck.IsChecked = _settings.EnableExternalAudioSource;
        SmartLyricAiCheck.IsChecked = _settings.EnableSmartLyricAi;
        AudioSpectrumCheck.IsChecked = _settings.EnableAudioSpectrum;
        AudioSpectrumCheck.IsEnabled = OperatingSystem.IsWindows();
        AudioEqualizerEnabledCheck.IsChecked = _settings.EnableAudioEqualizer;
        AudioDiagnosticsBtn.IsEnabled =
            OperatingSystem.IsWindows() &&
            _player is IAudioDiagnosticsAnalyzer &&
            _track?.SourcePathOrUri is { } path &&
            File.Exists(path);
        _loadingUi = true;
        if (!SelectComboByTag(AudioEqualizerPresetCombo, _settings.AudioEqualizerPreset))
            SelectComboByTag(AudioEqualizerPresetCombo, "Custom");
        double[] gains = AudioEqualizerPresets.NormalizeGains(_settings.AudioEqualizerBandGainsDb);
        for (int i = 0; i < _equalizerSliders.Length; i++)
            _equalizerSliders[i].Value = gains[i];
        UpdateEqualizerGainText(gains);
        _loadingUi = false;
        ExtraBounceCheck.IsChecked = _settings.EnableExtraBouncePhysics;
        SponsorVisibleCheck.IsChecked = _settings.SponsorVisible;
        ExperimentalPanel.IsVisible = true;
    }

    private async void ExpSave_Click(object? sender, RoutedEventArgs e)
    {
        _settings.EnableOnlineLyrics = OnlineLyricsCheck.IsChecked == true;
        _settings.EnableExternalAudioSource = ExternalAudioCheck.IsChecked == true;
        _settings.EnableSmartLyricAi = SmartLyricAiCheck.IsChecked == true;
        _settings.EnableAudioSpectrum = OperatingSystem.IsWindows() &&
                                        AudioSpectrumCheck.IsChecked == true;
        _settings.EnableAudioEqualizer = AudioEqualizerEnabledCheck.IsChecked == true;
        _settings.AudioEqualizerPreset =
            (AudioEqualizerPresetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Custom";
        _settings.AudioEqualizerBandGainsDb =
            AudioEqualizerPresets.NormalizeGains(GetEqualizerGainsFromUi());
        _settings.EnableExtraBouncePhysics = ExtraBounceCheck.IsChecked == true;
        _settings.SponsorVisible = SponsorVisibleCheck.IsChecked == true;
        _settings.Save();

        ApplyAudioEqualizerToPlayer();
        _experimental.ApplySettings(_settings);
        ConfigureSpectrum();
        SponsorBtn.IsVisible = _controlsVisible && _settings.SponsorVisible;
        ExperimentalPanel.IsVisible = false;

        try { await ReloadLyricsAsync(); }
        catch (Exception ex) { SetStatus("重新载入歌词失败：" + ex.Message); }
    }

    private void AudioEqualizerPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;

        string? presetId = (AudioEqualizerPresetCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (presetId != null &&
            AudioEqualizerPresets.TryGet(presetId, out var preset) &&
            preset.Id != "Custom")
        {
            _loadingUi = true;
            for (int i = 0; i < _equalizerSliders.Length; i++)
                _equalizerSliders[i].Value = preset.GainsDb[i];
            _loadingUi = false;
        }

        UpdateEqualizerGainText(GetEqualizerGainsFromUi());
        ApplyAudioEqualizerFromUi();
    }

    private void EqualizerSlider_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty) return;

        double[] gains = GetEqualizerGainsFromUi();
        UpdateEqualizerGainText(gains);
        if (_loadingUi) return;

        SelectComboByTag(AudioEqualizerPresetCombo, "Custom");
        ApplyAudioEqualizerFromUi();
    }

    private double[] GetEqualizerGainsFromUi() =>
        _equalizerSliders.Select(slider => slider.Value).ToArray();

    private void UpdateEqualizerGainText(IReadOnlyList<double> gains)
    {
        AudioEqualizerGainText.Text = string.Join(
            "   ",
            AudioEqualizerPresets.FrequenciesHz.Select((frequency, index) =>
                $"{frequency:0} Hz {gains[index]:+0;-0;0} dB"));
    }

    private void ApplyAudioEqualizerFromUi()
    {
        if (_player is not IAudioEqualizer equalizer) return;
        if (!equalizer.TrySetEqualizer(
                AudioEqualizerEnabledCheck.IsChecked == true,
                GetEqualizerGainsFromUi()))
            SetStatus("当前音频后端无法应用均衡器设置。");
    }

    private void ApplyAudioEqualizerToPlayer()
    {
        if (_player is not IAudioEqualizer equalizer) return;

        double[] gains = AudioEqualizerPresets.NormalizeGains(_settings.AudioEqualizerBandGainsDb);
        if (!equalizer.TrySetEqualizer(_settings.EnableAudioEqualizer, gains))
            SetStatus("当前音频后端不支持均衡器效果。");
    }

    private void CancelExperimentalChanges()
    {
        ExperimentalPanel.IsVisible = false;
        ApplyAudioEqualizerToPlayer();
    }

    private async void AnalyzeAudio_Click(object? sender, RoutedEventArgs e)
    {
        if (_audioDiagnosticsCts != null)
        {
            _audioDiagnosticsCts.Cancel();
            AudioDiagnosticsText.Text = "正在取消音频扫描…";
            return;
        }

        if (_player is not IAudioDiagnosticsAnalyzer analyzer ||
            _track?.SourcePathOrUri is not { } path ||
            !File.Exists(path))
        {
            AudioDiagnosticsText.Text = "请先载入可诊断的本地音频文件。";
            return;
        }

        var cts = new CancellationTokenSource();
        _audioDiagnosticsCts = cts;
        AudioDiagnosticsBtn.Content = "取消扫描";
        AudioDiagnosticsText.Text = "正在解码并扫描当前曲目…";

        try
        {
            AudioDiagnosticReport report = await analyzer.AnalyzeAsync(path, cts.Token);
            string clipping = report.ClippedSampleCount == 0
                ? "未发现明显削波"
                : $"检测到 {report.ClippedSampleCount:N0} 个接近满幅的样本";
            AudioDiagnosticsText.Text =
                $"{report.Format} · {report.SampleRateHz / 1000d:0.0} kHz · {report.ChannelCount} 声道 · " +
                $"估算文件平均码率 {report.EstimatedBitrateKbps:0} kbps\n" +
                $"峰值 {report.PeakDbfs:0.0} dBFS · RMS {report.RmsDbfs:0.0} dBFS · {clipping}\n" +
                $"扫描 {report.SamplesScanned:N0} 个样本 · 时长 {report.Duration:mm\\:ss}";
        }
        catch (OperationCanceledException)
        {
            AudioDiagnosticsText.Text = "音频扫描已取消。";
        }
        catch (Exception ex)
        {
            AudioDiagnosticsText.Text = "音频诊断失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_audioDiagnosticsCts, cts))
            {
                _audioDiagnosticsCts = null;
                AudioDiagnosticsBtn.Content = "扫描当前曲目音频";
                AudioDiagnosticsBtn.IsEnabled =
                    OperatingSystem.IsWindows() && _player is IAudioDiagnosticsAnalyzer;
            }
            cts.Dispose();
        }
    }

    private void ShowSponsorPanel()
    {
        SponsorTitleText.Text = _sponsor.SponsorTitle;
        (SponsorQrImage.Source as IDisposable)?.Dispose();
        SponsorQrImage.Source = null;

        try
        {
            string? custom = _sponsor.ResolveQrImagePath();
            if (custom != null)
            {
                SponsorQrImage.Source = new Bitmap(custom);
                SponsorHintText.Text = "感谢支持《梦之音乐》开源项目";
            }
            else
            {
                using var s = AssetLoader.Open(new Uri("avares://DreamMusic.UI/Assets/SponsorQrPlaceholder.png"));
                SponsorQrImage.Source = new Bitmap(s);
                SponsorHintText.Text = "把收款码图片命名为 sponsor_qr.png，放进应用数据目录即可替换这里";
            }
        }
        catch
        {
            SponsorHintText.Text = "收款码图片读取失败";
        }

        SponsorPanel.IsVisible = true;
    }

    // ------------------------------------------------------------------ 杂项

    private void SetStatus(string text) => StatusText.Text = text;

    private static async Task<string> CopyToAudioCacheAsync(IStorageFile file)
    {
        string dir = AudioCacheDir();
        Directory.CreateDirectory(dir);

        string name = file.Name;
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');

        string dest = Path.Combine(dir, $"{Guid.NewGuid():N}_{name}");
        await using var src = await file.OpenReadAsync();
        await using var dst = File.Create(dest);
        await src.CopyToAsync(dst);
        return dest;
    }

    private static string AudioCacheDir() => Path.Combine(Path.GetTempPath(), "dreammusic_audio");

    private static bool IsAudioCachePath(string path)
    {
        string cacheDirectory = Path.GetFullPath(AudioCacheDir()) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(cacheDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanAudioCache(string? keepPath = null)
    {
        try
        {
            string dir = AudioCacheDir();
            if (!Directory.Exists(dir)) return;
            string? keepFullPath = keepPath == null ? null : Path.GetFullPath(keepPath);
            foreach (var f in Directory.GetFiles(dir))
            {
                if (keepFullPath != null &&
                    string.Equals(Path.GetFullPath(f), keepFullPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                try { File.Delete(f); } catch { /* 正在使用的文件删不掉就算了 */ }
            }
        }
        catch
        {
            // 清缓存失败不影响使用
        }
    }
}
