using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace DreamMusic.Ripple;

/// <summary>水波纹独立进程的 Avalonia 应用宿主（无 XAML，代码建窗）。</summary>
public class RippleApp : Application
{
    public override void Initialize()
    {
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new RippleOverlayWindow();
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => window.StopServer();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
