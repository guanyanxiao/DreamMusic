using Avalonia;

namespace DreamMusic.Ripple;

/// <summary>
/// 点击水波纹独立进程：只负责在屏幕上画点击扩散的半透明圆波并渐隐。
/// 不依赖 WebView2 / Chromium，不引浏览器内核；由主程序经命名管道下发坐标与档位。
/// </summary>
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
        => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<RippleApp>()
            .UsePlatformDetect()
            .LogToTrace();
}
