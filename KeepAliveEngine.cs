using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace BluetoothKeepAlive;

/// <summary>
/// Drives the tray icon color.
///   Protecting   → bright blue   (silence keepalive active, no real audio)
///   AudioPlaying → gray          (real audio is flowing, we yield)
///   Paused       → red           (paused or disabled)
///   NoDevice     → orange        (no audio device / error)
/// </summary>
public enum KeepAliveIconState
{
    Protecting,
    AudioPlaying,
    Paused,
    NoDevice
}

/// <summary>
/// Core engine: monitors the default audio playback device.
/// When no real audio is playing, continuously plays digital silence
/// via WASAPI to keep the Bluetooth A2DP stream active.
/// When real audio is detected, stops the silence stream.
/// 
/// This prevents Ghost Connection on any Bluetooth speaker —
/// no brand filter, no idle timer, zero-delay protection.
/// </summary>
public sealed class KeepAliveEngine : IDisposable
{
    private readonly MMDeviceEnumerator _deviceEnumerator;
    private readonly System.Threading.Timer _timer;
    private readonly object _lock = new();

    // ── Continuous silence player state ───────────────────────────
    private WasapiOut? _silencePlayer;
    private bool _silenceActive;
    private string? _currentDeviceName;

    // ── General state ─────────────────────────────────────────────
    private bool _disposed;
    private bool _isRunning;
    private bool _isPaused;

    // ── Configuration ──────────────────────────────────────────────

    /// <summary>Check device status every 3 seconds (fast enough to
    /// catch any gap before A2DP goes idle, light on CPU).</summary>
    private const int CheckIntervalMs = 3000;

    /// <summary>Peak value above which we consider real audio is
    /// playing (approximately -60 dB).</summary>
    private const float AudioThreshold = 0.001f;

    /// <summary>WASAPI shared-mode buffer latency (ms).</summary>
    private const int WasapiLatencyMs = 100;

    /// <summary>Seconds to wait after resume before checking device
    /// (gives the Bluetooth stack time to reconnect).</summary>
    private const int PostSleepDelaySec = 5;

    // ── Events ─────────────────────────────────────────────────────

    public event Action<string>? OnLog;
    public event Action<string, KeepAliveIconState>? OnStatusChanged;

    // ── Public properties ──────────────────────────────────────────

    public bool IsPaused => _isPaused;
    public bool IsRunning => _isRunning;

    // ── Lifecycle ──────────────────────────────────────────────────

    public KeepAliveEngine()
    {
        _deviceEnumerator = new MMDeviceEnumerator();
        _timer = new System.Threading.Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public void Start()
    {
        if (_isRunning) return;
        _isRunning = true;
        _isPaused = false;
        _timer.Change(0, CheckIntervalMs);
        OnLog?.Invoke("保活服务已启动（持续静音模式）");
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        StopSilence();
        _currentDeviceName = null;
        OnLog?.Invoke("保活服务已停止");
        OnStatusChanged?.Invoke("已停止", KeepAliveIconState.Paused);
    }

    public void Pause()
    {
        _isPaused = true;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        StopSilence();
        OnLog?.Invoke("已暂停");
        OnStatusChanged?.Invoke("已暂停", KeepAliveIconState.Paused);
    }

    public void Resume()
    {
        _isPaused = false;
        _timer.Change(0, CheckIntervalMs);
        OnLog?.Invoke("已恢复");
    }

    // ── Sleep / Resume handling ────────────────────────────────────

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            OnLog?.Invoke("系统进入睡眠");
            StopSilence();
        }
        else if (e.Mode == PowerModes.Resume)
        {
            OnLog?.Invoke("系统从睡眠恢复");

            if (_isRunning && !_isPaused)
                _timer.Change(CheckIntervalMs, CheckIntervalMs);

            // Schedule a delayed check — Bluetooth needs a few seconds
            // to reconnect after the system wakes up.
            Task.Run(() =>
            {
                Thread.Sleep(PostSleepDelaySec * 1000);

                lock (_lock)
                {
                    if (!_isRunning || _isPaused || _disposed)
                        return;

                    OnLog?.Invoke("睡眠恢复后检查设备");
                    try { CheckDevice(); }
                    catch (Exception ex)
                    {
                        OnLog?.Invoke($"睡眠恢复后检查失败：{ex.Message}");
                    }
                }
            });
        }
    }

    // ── Session lock/unlock handling ───────────────────────────────

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            OnLog?.Invoke("屏幕已锁定");
            // Force an immediate check — if no audio is playing,
            // start silence right away to prevent A2DP idle.
            if (_isRunning && !_isPaused)
                _timer.Change(0, CheckIntervalMs);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            OnLog?.Invoke("屏幕已解锁");
            if (_isRunning && !_isPaused)
                _timer.Change(0, CheckIntervalMs);
        }
    }

    // ── Core logic ─────────────────────────────────────────────────

    private void OnTimerTick(object? state)
    {
        lock (_lock)
        {
            if (!_isRunning || _isPaused || _disposed)
                return;

            try
            {
                CheckDevice();
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"检测出错：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// Main check: read the default device's audio peak level,
    /// then start or stop the continuous silence stream.
    /// </summary>
    private void CheckDevice()
    {

        // 1. Get the default render (playback) device for reading
        MMDevice readDevice;
        try
        {
            readDevice = _deviceEnumerator.GetDefaultAudioEndpoint(
                DataFlow.Render, Role.Multimedia);
        }
        catch
        {
            // No default audio device
            if (_silenceActive)
            {
                OnLog?.Invoke("未检测到音频设备，停止静音保活");
                StopSilence();
            }
            _currentDeviceName = null;
            OnStatusChanged?.Invoke("无音频设备", KeepAliveIconState.NoDevice);
            return;
        }

        string deviceName;
        float peakValue;
        try
        {
            using (readDevice)
            {
                deviceName = readDevice.FriendlyName;
                peakValue = readDevice.AudioMeterInformation.MasterPeakValue;
            }
        }
        catch (Exception ex)
        {
            OnLog?.Invoke($"读取设备状态失败：{ex.Message}");
            OnStatusChanged?.Invoke("设备读取失败", KeepAliveIconState.NoDevice);
            return;
        }

        // 2. Log device changes
        if (_currentDeviceName != deviceName)
        {
            _currentDeviceName = deviceName;
            StopSilence(); // Device changed — recreate silence player on new device
            OnLog?.Invoke($"当前设备：{deviceName}");
        }

        // 3. Determine if real audio is playing
        bool hasRealAudio = peakValue > AudioThreshold;

        if (hasRealAudio)
        {
            // Real audio is flowing — stop our silence stream if running
            if (_silenceActive)
            {
                OnLog?.Invoke($"检测到音频播放，停止静音保活 - {deviceName}");
                StopSilence();
            }
            OnStatusChanged?.Invoke($"音频：{deviceName}", KeepAliveIconState.AudioPlaying);
        }
        else
        {
            // No real audio — ensure silence stream is running
            if (!_silenceActive)
            {
                OnLog?.Invoke($"无音频，启动静音保活 - {deviceName}");
                StartSilence();
            }
            OnStatusChanged?.Invoke(
                _silenceActive
                    ? $"保活：{deviceName}"
                    : $"准备：{deviceName}",
                KeepAliveIconState.Protecting);
        }
    }

    // ── Continuous silence playback ───────────────────────────────

    /// <summary>
    /// Open a WASAPI shared-mode stream on the default render device
    /// and continuously play digital silence (all-zero PCM).
    /// The stream stays active until real audio is detected.
    /// </summary>
    private void StartSilence()
    {
        StopSilence(); // Clean up any leftover instance

        try
        {
            var device = _deviceEnumerator.GetDefaultAudioEndpoint(
                DataFlow.Render, Role.Multimedia);

            // Use the device's native mix format for guaranteed compatibility
            WaveFormat format;
            try
            {
                format = device.AudioClient.MixFormat;
            }
            catch
            {
                format = new WaveFormat(44100, 16, 2);
            }

            var silenceProvider = new SilenceProvider(format);

            // WasapiOut takes ownership of the MMDevice and disposes it.
            _silencePlayer = new WasapiOut(
                device,
                AudioClientShareMode.Shared,
                useEventSync: false,
                latency: WasapiLatencyMs);

            _silencePlayer.Init(silenceProvider);
            _silencePlayer.Play();
            _silenceActive = true;
        }
        catch (Exception ex)
        {
            OnLog?.Invoke($"启动静音保活失败：{ex.Message}");
            _silencePlayer = null;
            _silenceActive = false;
        }
    }

    /// <summary>
    /// Stop and dispose the continuous silence stream.
    /// </summary>
    private void StopSilence()
    {
        if (_silencePlayer == null)
        {
            _silenceActive = false;
            return;
        }

        try
        {
            _silencePlayer.Stop();
        }
        catch { }

        try
        {
            _silencePlayer.Dispose();
        }
        catch { }

        _silencePlayer = null;
        _silenceActive = false;
    }

    // ── Manual trigger (for tray double-click) ────────────────────

    /// <summary>
    /// Force an immediate device check (used after manual operations).
    /// </summary>
    public void CheckNow()
    {
        Task.Run(() =>
        {
            lock (_lock)
            {
                if (!_isRunning || _isPaused || _disposed)
                    return;
                try { CheckDevice(); }
                catch (Exception ex)
                {
                    OnLog?.Invoke($"手动检查失败：{ex.Message}");
                }
            }
        });
    }

    // ── Dispose ────────────────────────────────────────────────────

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;

        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _timer.Dispose();

        StopSilence();
        _deviceEnumerator.Dispose();
    }
}
