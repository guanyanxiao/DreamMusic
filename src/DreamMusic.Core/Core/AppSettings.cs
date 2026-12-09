using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamMusic.Core;

/// <summary>
/// 设置持久化（JSON）。原版“应用并保存”实际没有保存，这里补上。
/// </summary>
public sealed class AppSettings
{
    public BackdropMode Backdrop { get; set; } = BackdropMode.MicaLike;
    public LyricTextColorMode TextColor { get; set; } = LyricTextColorMode.White;
    public double LyricFontSize { get; set; } = 32;
    public string LyricFontFamily { get; set; } = "Default";
    public bool LyricAutoColor { get; set; } = true;
    public string LyricCustomColor { get; set; } = "#FF72C7FF";
    public bool LyricBounceEnabled { get; set; } = true;
    public double LyricBounceIntensity { get; set; } = 1;
    // 歌词显示样式偏好：Auto=按数据自动；Word=逐字点亮；Sentence=整句渐入
    public LyricStylePreference LyricStyle { get; set; } = LyricStylePreference.Auto;
    // 歌词获取顺序：用户可在上移/下移里自由排，默认 内嵌 > 本地 > 网络；网络为预留接口，取不到自动跳过
    public List<LyricSourceKind> LyricSearchOrder { get; set; } =
        new() { LyricSourceKind.Embedded, LyricSourceKind.Local, LyricSourceKind.Online };
    public double PlayerButtonSize { get; set; } = 48;
    public double PlayerIconSize { get; set; } = 22;
    public string PlayerControlPreset { get; set; } = "Glass";
    public string PlayerIconColor { get; set; } = "#FFF4F6F8";
    public double ProgressThickness { get; set; } = 3;
    public string ProgressColor { get; set; } = "#FF168BFF";
    public string? BackgroundImagePath { get; set; }
    public bool ShowAlbumCover { get; set; } = true;
    public bool ShowTrackInfo { get; set; } = true;
    public bool ShowProgressTimeline { get; set; } = true;
    public bool ShowPlaybackButtons { get; set; } = true;
    public bool ShowInlineLyrics { get; set; } = true;
    public bool ShowBottomActionBar { get; set; } = true;
    public bool AutoHideDecorationsInTransparent { get; set; } = true;
    public bool ShowInAppSpectrum { get; set; }
    public SpectrumInputSource SpectrumInputSource { get; set; } = SpectrumInputSource.CurrentPlayer;
    public SpectrumPlacement SpectrumPlacement { get; set; } = SpectrumPlacement.Bottom;
    public SpectrumDirection SpectrumDirection { get; set; } = SpectrumDirection.Forward;
    public SpectrumColorMode SpectrumColorMode { get; set; } = SpectrumColorMode.ThemeColor;
    public int SpectrumXOffset { get; set; }
    public int SpectrumYOffset { get; set; }
    public int SpectrumBarCount { get; set; } = 64;
    public double SpectrumBarWidth { get; set; } = 3;
    public double SpectrumBarLength { get; set; } = 90;
    public double SpectrumSpacing { get; set; } = 3;
    public string SpectrumColor { get; set; } = "#B3FF72C7";
    // 频谱样式：Bars 圆角渐变柱状 / Wave 波浪线 / Radial 圆环放射 / Particles 节拍粒子
    public SpectrumStyle SpectrumStyle { get; set; } = SpectrumStyle.Bars;
    // 圆环放射：FullCircle 整圆 / Arch 半圆拱形
    public RadialRingMode SpectrumRadialMode { get; set; } = RadialRingMode.FullCircle;
    // 独立飘浮光点（不绑定频谱样式，可单独开）
    public bool SpectrumFloatingParticles { get; set; } = true;
    // 倒挂：条向反方向生长（向下长）
    public bool SpectrumInverted { get; set; }
    // 整体镜像翻转
    public bool SpectrumMirrored { get; set; }
    // 右上角时间 / 农历叠加显示（独立开关，默认关，不做壁纸）
    public bool ShowClockOverlay { get; set; }
    // 右上角时间字体样式：A 传统雅致(朱雀仿宋) / B 剑仙锋利(霞鹜文楷·默认) / C 草书泼墨(霞鹜臻楷) / D 硬朗剑痕(思源宋体)
    public string ClockFontStyle { get; set; } = "B";
    // 点击水波纹档位：Off 关闭 / Low 低配 / Mid 中配 / High 高配（独立小进程绘制，可单独结束）
    public RippleLevel RippleLevel { get; set; } = RippleLevel.Off;
    // 窗口失活（最小化/失去焦点）时美化进程行为：Pause 暂停保留进程 / StopFreeMemory 停止释放内存
    public RippleOnInactive RippleOnInactive { get; set; } = RippleOnInactive.Pause;

    public bool EnableOnlineLyrics { get; set; }
    public bool EnableExternalAudioSource { get; set; }
    public bool EnableExtraBouncePhysics { get; set; }
    public bool EnableSmartLyricAi { get; set; }
    public bool EnableAudioSpectrum { get; set; }
    public bool EnableAudioEqualizer { get; set; }
    public string AudioEqualizerPreset { get; set; } = "Flat";
    public double[] AudioEqualizerBandGainsDb { get; set; } = new double[10];
    public bool SponsorVisible { get; set; }

    // 持久化曲库：只记录歌曲信息（路径/歌名/歌手/专辑），不复制源文件，扫描到的歌存这里
    public List<LibraryEntry> Library { get; set; } = new();
    // 收藏列表：纯记录，路径为唯一身份证，不搬文件
    public List<LibraryEntry> Favorites { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string DataDirectory
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DreamMusic");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string FilePath => Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
        }
        catch
        {
            // 设置文件损坏时回到默认值，不影响启动
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 保存失败不应该让播放器崩溃
        }
    }
}
