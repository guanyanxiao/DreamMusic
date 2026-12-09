using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace DreamMusic.Ripple;

/// <summary>
/// 全屏透明置顶点击穿透覆盖层：只画点击扩散的半透明圆波并渐隐。
/// 后台命名管道线程接收主程序下发的 cfg / clk / pause / resume / bye。
/// </summary>
public sealed class RippleOverlayWindow : Window
{
    private const string PipeName = "DreamMusicRipplePipe";

    private readonly RippleCanvas _canvas = new();
    private CancellationTokenSource? _serverCts;
    private Thread? _serverThread;

    public RippleOverlayWindow()
    {
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ExtendClientAreaToDecorationsHint = true;

        Content = _canvas;

        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        // 覆盖主屏全屏（DIP 坐标与主程序 PointToScreen 下发的物理像素在 100% 缩放下一致）。
        var screen = Screens.All.FirstOrDefault(s => s.IsPrimary) ?? Screens.All[0];
        Position = new PixelPoint((int)screen.Bounds.X, (int)screen.Bounds.Y);
        Width = screen.Bounds.Width;
        Height = screen.Bounds.Height;

        MakeClickThrough();
        StartServer();
    }

    private void OnClosed(object? sender, EventArgs e) => StopServer();

    // ---------- 命名管道服务端 ----------

    public void StartServer()
    {
        _serverCts = new CancellationTokenSource();
        _serverThread = new Thread(ServerLoop) { IsBackground = true, Name = "RipplePipeServer" };
        _serverThread.Start();
    }

    public void StopServer()
    {
        _serverCts?.Cancel();
        try { _serverThread?.Join(500); } catch { }
    }

    private void ServerLoop()
    {
        var token = _serverCts!.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                server.WaitForConnectionAsync(token).GetAwaiter().GetResult();

                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    Dispatch(line);
                }
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                // 客户端断开 / 管道异常：短暂等待后重连，主程序会重新拉起或重连。
                Thread.Sleep(200);
            }
        }
    }

    private void Dispatch(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var t = root.GetProperty("t").GetString();
            switch (t)
            {
                case "c": // cfg：档位参数
                    double r = root.GetProperty("r").GetDouble();
                    double f = root.GetProperty("f").GetDouble();
                    Dispatcher.UIThread.Post(() => _canvas.ApplyPreset(r, f));
                    break;
                case "k": // clk：点击坐标
                    double x = root.GetProperty("x").GetDouble();
                    double y = root.GetProperty("y").GetDouble();
                    Dispatcher.UIThread.Post(() => _canvas.AddClick(x, y));
                    break;
                case "p": // pause：挂起渲染（进程保留，不占 GPU）
                    Dispatcher.UIThread.Post(() => _canvas.StopRendering());
                    break;
                case "r": // resume：恢复渲染
                    Dispatcher.UIThread.Post(() => _canvas.StartRendering());
                    break;
                case "b": // bye / stop：干净退出
                    Dispatcher.UIThread.Post(Close);
                    break;
            }
        }
        catch
        {
            // 非法行忽略，不断开连接。
        }
    }

    // ---------- 点击穿透（仅 Windows 生效，64 位安全 Ptr 版） ----------

    private void MakeClickThrough()
    {
        if (!OperatingSystem.IsWindows()) return;
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return;

        const int GWL_EXSTYLE = -20;
        const nint WS_EX_LAYERED = 0x00080000;
        const nint WS_EX_TRANSPARENT = 0x00000020;
        const nint WS_EX_NOACTIVATE = 0x08000000;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020;

        var exStyle = IsWin7OrGreater
            ? GetWindowLongPtrW(handle, GWL_EXSTYLE)
            : GetWindowLongW(handle, GWL_EXSTYLE);
        var newStyle = exStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        if (IsWin7OrGreater)
            SetWindowLongPtrW(handle, GWL_EXSTYLE, newStyle);
        else
            SetWindowLongW(handle, GWL_EXSTYLE, newStyle);

        SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private static bool IsWin7OrGreater => Environment.OSVersion.Version.Major >= 6;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern nint GetWindowLongW(nint hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern nint SetWindowLongW(nint hWnd, int nIndex, nint dwNewLong);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
