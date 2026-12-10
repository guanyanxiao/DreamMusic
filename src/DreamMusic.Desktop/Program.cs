using Avalonia;
using DreamMusic.Fonts;

namespace DreamMusic.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 告诉共用界面：电脑端用 NAudio 播放
        App.PlayerFactory = () => new NAudioPlayer();
        App.WindowBackdropController = new WindowsWindowBackdropController();
        App.WindowInputController = new WindowsWindowInputController();
        App.SystemAudioSpectrumSourceFactory = () => new WasapiLoopbackSpectrumSource();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .ConfigureFonts(fontManager =>
            {
                // 注册 Assets/Fonts 全部内嵌 OFL 字体到 fonts:DreamMusicFonts，
                // 时钟/歌词按字体内部 nameID1 族名引用，避免静默回退系统默认。
                fontManager.AddFontCollection(new DreamMusicFontCollection());
            })
            .LogToTrace();
}
