using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using DreamMusic.Core;

namespace DreamMusic.Desktop;

/// <summary>
/// 水波纹独立进程宿主：懒启动 DreamMusic.Ripple.exe，经命名管道下发 cfg/clk/pause/resume/bye。
/// 进程可被单独结束（卡顿即杀），主程序与音频不受影响。
/// </summary>
internal sealed class RippleProcessHost : IRippleEffectService
{
    private const string PipeName = "DreamMusicRipplePipe";

    private readonly object _lock = new();
    private Process? _process;
    private NamedPipeClientStream? _pipe;
    private StreamWriter? _writer;
    private RippleLevel _level = RippleLevel.Off;
    private RipplePreset _preset = RipplePresets.Off;
    private bool _paused;
    private long _lastClickTick;

    public void Configure(RippleLevel level)
    {
        lock (_lock)
        {
            _level = level;
            _preset = RipplePresets.For(level);
            if (level == RippleLevel.Off)
            {
                Shutdown();
                return;
            }

            EnsureStarted();
            SendCfg();
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (_paused) return;
            if (_writer == null) return; // 进程未起，无需暂停
            _paused = true;
            Send("{\"t\":\"p\"}");
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (_paused)
            {
                _paused = false;
                Send("{\"t\":\"r\"}");
                return;
            }

            // 进程已被 stop（释放内存）：重新拉起并下发当前档位。
            if (_level != RippleLevel.Off && (_process == null || _process.HasExited || _writer == null))
            {
                EnsureStarted();
                SendCfg();
            }
        }
    }

    public void TriggerClick(double x, double y)
    {
        lock (_lock)
        {
            if (_level == RippleLevel.Off || _writer == null) return;

            var now = Environment.TickCount64;
            if (!_preset.Continuous && _preset.ClickIntervalMs > 0 &&
                now - _lastClickTick < _preset.ClickIntervalMs)
                return;
            _lastClickTick = now;

            Send($"{{\"t\":\"k\",\"x\":{x.ToString(CultureInfo.InvariantCulture)},\"y\":{y.ToString(CultureInfo.InvariantCulture)}}}");
        }
    }

    public void Shutdown()
    {
        lock (_lock)
        {
            _paused = false;
            try { Send("{\"t\":\"b\"}"); } catch { }

            try { _writer?.Dispose(); } catch { }
            try { _pipe?.Dispose(); } catch { }
            _writer = null;
            _pipe = null;

            if (_process != null && !_process.HasExited)
            {
                if (!_process.WaitForExit(800))
                {
                    try { _process.Kill(); } catch { }
                }
            }
            _process = null;
        }
    }

    // ---------- 内部 ----------

    private void EnsureStarted()
    {
        if (_process != null && !_process.HasExited && _writer != null) return;

        var exe = Path.Combine(AppContext.BaseDirectory, "DreamMusic.Ripple.exe");
        if (!File.Exists(exe)) return;

        try
        {
            _process = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory
            });
        }
        catch
        {
            _process = null;
            return;
        }

        // 服务端刚启动可能尚未监听，重试约 3 秒。
        for (var i = 0; i < 30; i++)
        {
            try
            {
                var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(100);
                _pipe = client;
                _writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                break;
            }
            catch
            {
                Thread.Sleep(100);
            }
        }
    }

    private void SendCfg()
    {
        if (_writer == null) return;
        Send($"{{\"t\":\"c\",\"i\":{_preset.ClickIntervalMs}," +
             $"\"r\":{_preset.Radius.ToString(CultureInfo.InvariantCulture)}," +
             $"\"f\":{_preset.FadeMs.ToString(CultureInfo.InvariantCulture)}," +
             $"\"cont\":{(_preset.Continuous ? "true" : "false")}}}");
    }

    private void Send(string json)
    {
        try { _writer?.WriteLine(json); } catch { }
    }
}
