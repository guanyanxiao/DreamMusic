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
    private const int RestoreInterfaceHotKeyId = 0x4D52;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkR = 0x52;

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
    private readonly DispatcherTimer _transparencyRefreshTimer;
    // 透明踢一脚的阶段：0=未开始，1=已先设 Mica，等待第二步清除切回
    private int _transparencyKickStage;
    private readonly List<IStorageFile> _playlist = new();
    private readonly TranslateTransform _playbackControlsTransform = new(0, 0);
    private readonly Slider[] _equalizerSliders;

    private IAudioPlayer? _player;
    private IAudioSpectrumSource? _spectrumSource;
    private ISystemAudioSpectrumSource? _systemSpectrumSource;
    private float[]? _spectrumValues;
    private LyricOverlayWindow? _overlay;
    private TrackInfo? _track;
    private IReadOnlyList<LyricLine> _lines = Array.Empty<LyricLine>();
    private Bitmap? _coverBitmap;
    private Bitmap? _backgroundBitmap;
    private ISystemAudioSpectrumSource? _subscribedSystemSpectrumSource;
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
        _transparencyRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _transparencyRefreshTimer.Tick += (_, _) =>
        {
            _transparencyRefreshTimer.Stop();
            if (!_attached || _settings.Backdrop != BackdropMode.Transparent)
                return;

            // 「魔法打败魔法」：最小化恢复后 DWM 会把残留材质贴回，导致全透明掉成磨砂。
            // 分两步踢：第一步先真把系统背板设成 Mica，让 DWM 重新认下材质；
            // 第二步（再隔 50ms）清掉系统背板并把 hint 切回 Transparent，逼 DWM 重新走全透明。
            if (_transparencyKickStage == 0)
            {
                _transparencyKickStage = 1;
                ApplyTransparentKickToMica();
                _transparencyRefreshTimer.Start();
                return;
            }

            _transparencyKickStage = 0;
            ApplyThemeAndBackdrop(forceReapply: true);
            LogTransparencyState("delayed refresh");
        };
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
        ApplyThemeAndBackdrop();
        UpdatePlayButton();
        PlayerLayout.SizeChanged += (_, _) => UpdatePlayerLayout();
        MainScrollViewer.SizeChanged += (_, _) => UpdatePlayerLayout();

        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }