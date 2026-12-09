namespace DreamMusic.Core;

/// <summary>
/// 点击水波纹档位：关闭 / 低配 / 中配 / 高配。
/// 水波纹由独立的 DreamMusic.Ripple.exe 进程绘制，主程序经命名管道下发坐标与档位。
/// </summary>
public enum RippleLevel
{
    /// <summary>关闭：不拉起美化进程，完全不占用资源。</summary>
    Off,
    /// <summary>低配：约 2 秒才允许一次点击，小波纹、短淡出。</summary>
    Low,
    /// <summary>中配：600ms 间隔，中波纹。</summary>
    Mid,
    /// <summary>高配：可连续点击，大波纹。</summary>
    High
}

/// <summary>
/// 窗口失活（最小化 / 失去焦点）时美化进程的行为，对齐 Wallpaper Engine 的 Pause / Stop。
/// </summary>
public enum RippleOnInactive
{
    /// <summary>暂停：进程保留存活，渲染循环挂起（不绘制、不占 GPU），切回立即 resume，无需重新拉起。</summary>
    Pause,
    /// <summary>停止（释放内存）：彻底结束美化进程，内存全部释放；切回时重新拉起。</summary>
    StopFreeMemory
}

/// <summary>单个档位的渲染与防抖参数。</summary>
/// <param name="ClickIntervalMs">点击防抖间隔（毫秒）；0 表示不限制（允许连续）。</param>
/// <param name="Radius">扩散半径（DIP/物理像素）。</param>
/// <param name="FadeMs">自动淡出时长（毫秒）。</param>
/// <param name="Continuous">是否允许连续点击。</param>
public sealed record RipplePreset(int ClickIntervalMs, double Radius, double FadeMs, bool Continuous);

/// <summary>各档位的固定参数表。</summary>
public static class RipplePresets
{
    /// <summary>关闭：无波纹。</summary>
    public static readonly RipplePreset Off = new(0, 0, 0, false);
    /// <summary>低配：约 2 秒一次，小波纹 90px，900ms 淡出。</summary>
    public static readonly RipplePreset Low = new(2000, 90, 900, false);
    /// <summary>中配：600ms 间隔，中波纹 130px，1100ms 淡出。</summary>
    public static readonly RipplePreset Mid = new(600, 130, 1100, false);
    /// <summary>高配：不限制间隔，大波纹 170px，1300ms 淡出，可连续点击。</summary>
    public static readonly RipplePreset High = new(0, 170, 1300, true);

    public static RipplePreset For(RippleLevel level) => level switch
    {
        RippleLevel.Low => Low,
        RippleLevel.Mid => Mid,
        RippleLevel.High => High,
        _ => Off
    };
}

/// <summary>
/// 水波纹服务（平台注入接口）。Desktop 实现为拉起独立 DreamMusic.Ripple.exe 进程，
/// 经命名管道下发点击坐标与档位；共享 UI 只经 App.RippleEffect 调用，不感知进程。
/// 进程可被单独结束（卡顿即杀），主程序与音频不受影响。
/// </summary>
public interface IRippleEffectService
{
    /// <summary>按档位配置；Off 时彻底结束独立进程、释放 GPU/内存。</summary>
    void Configure(RippleLevel level);

    /// <summary>暂停：进程保留存活，渲染循环挂起（停止绘制、不占 GPU），不退出。</summary>
    void Pause();

    /// <summary>恢复：暂停过的发 resume；若进程已被停止则重新拉起并下发当前档位。</summary>
    void Resume();

    /// <summary>在屏幕坐标 (x,y) 触发一次波纹（由实现侧按档位做防抖节流）。</summary>
    void TriggerClick(double x, double y);

    /// <summary>应用退出 / 关闭档位 / 停止释放内存：干净结束进程，释放全部资源。</summary>
    void Shutdown();
}
