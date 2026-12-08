using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DreamMusic.Core;
using DreamMusic.Views;

namespace DreamMusic;

public partial class App : Application
{
    /// <summary>平台项目（Desktop / Android）启动时各自注册自己的播放器实现</summary>
    public static Func<IAudioPlayer> PlayerFactory { get; set; } =
        () => throw new InvalidOperationException("平台项目没有注册播放器（App.PlayerFactory）");

    public static IWindowBackdropController? WindowBackdropController { get; set; }
    public static IWindowInputController? WindowInputController { get; set; }

    public static LifecycleController Lifecycle { get; } = new();
    public static ExperimentalRegistry Experimental { get; } = new();
    public static AppSettings Settings { get; } = AppSettings.Load();

    /// <summary>应用被切到后台时由平台项目触发（Android 的 OnPause）：播放器收到后立刻暂停并停掉渲染循环</summary>
    public static event Action? SuspendRequested;
    public static void RaiseSuspend() => SuspendRequested?.Invoke();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            desktop.Exit += (_, _) => Lifecycle.DisposeAll();
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            single.MainView = new MainView();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
