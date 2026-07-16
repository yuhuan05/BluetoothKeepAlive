using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BluetoothKeepAlive;

/// <summary>
/// System-tray application: icon, context menu, and user interaction.
/// </summary>
public sealed class TrayApplication : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly KeepAliveEngine _engine;
    private readonly SynchronizationContext? _uiContext;

    private bool _keepAliveEnabled = true;
    private bool _disposed;

    // Menu items (kept as fields so we can update their text)
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _keepAliveItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _autoStartItem;

    // Pre-rendered icons for different states
    private readonly Icon _iconActive;    // Blue   — silence keepalive active (protecting)
    private readonly Icon _iconIdle;      // Gray   — real audio playing (idle)
    private readonly Icon _iconPaused;    // Red    — paused / disabled
    private readonly Icon _iconInactive;  // Orange — no device / error

    // ── P/Invoke to destroy HICON handles ─────────────────────────

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    // ── Constructor ────────────────────────────────────────────────

    public TrayApplication()
    {
        // WinForms message loop hasn't started yet when this constructor runs,
        // so SynchronizationContext.Current may be null. Explicitly create a
        // WindowsFormsSynchronizationContext so engine events can marshal back
        // to the UI thread and update the tray menu in real time.
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        // Create state icons
        _iconActive   = CreateIcon(Color.FromArgb(0, 120, 215));    // Bright Blue — silence keepalive active
        _iconIdle     = CreateIcon(Color.FromArgb(160, 160, 160));  // Gray        — real audio playing (idle)
        _iconPaused   = CreateIcon(Color.FromArgb(200, 50, 50));    // Red         — paused / disabled
        _iconInactive = CreateIcon(Color.FromArgb(210, 130, 0));    // Orange      — no device / error

        // Create engine
        _engine = new KeepAliveEngine();
        _engine.OnLog += msg => Logger.Log(msg);
        _engine.OnStatusChanged += OnEngineStatusChanged;

        // Build context menu
        var contextMenu = new ContextMenuStrip();

        _statusItem = new ToolStripMenuItem("启动中...")
        {
            Enabled = false
        };
        contextMenu.Items.Add(_statusItem);
        contextMenu.Items.Add(new ToolStripSeparator());

        _keepAliveItem = new ToolStripMenuItem("保持连接", null, OnToggleKeepAlive)
        {
            Checked = true
        };
        contextMenu.Items.Add(_keepAliveItem);

        _pauseItem = new ToolStripMenuItem("暂停", null, OnTogglePause);
        contextMenu.Items.Add(_pauseItem);

        contextMenu.Items.Add(new ToolStripSeparator());

        _autoStartItem = new ToolStripMenuItem("开机启动", null, OnToggleAutoStart)
        {
            Checked = AutoStartHelper.IsEnabled()
        };
        contextMenu.Items.Add(_autoStartItem);

        contextMenu.Items.Add(new ToolStripSeparator());

        contextMenu.Items.Add("日志", null, OnOpenLogFolder);

        contextMenu.Items.Add(new ToolStripSeparator());

        contextMenu.Items.Add("退出", null, OnExit);

        // Create tray icon
        _notifyIcon = new NotifyIcon
        {
            Icon = _iconIdle,
            Visible = true,
            Text = "蓝牙保活"
        };
        _notifyIcon.ContextMenuStrip = contextMenu;
        _notifyIcon.DoubleClick += (_, _) => OnTogglePause(null, null!);

        // Start engine
        if (_keepAliveEnabled)
            _engine.Start();
    }

    // ── Engine event handlers (marshal to UI thread) ───────────────

    private void OnEngineStatusChanged(string status, KeepAliveIconState state)
    {
        _uiContext?.Post(_ =>
        {
            if (_disposed) return;

            _statusItem.Text = status;

            // NotifyIcon.Text is limited to 63 characters
            _notifyIcon.Text = status.Length > 63 ? status[..63] : status;

            if (_engine.IsPaused || !_keepAliveEnabled)
                _notifyIcon.Icon = _iconPaused;    // Red    — paused / disabled
            else
                _notifyIcon.Icon = state switch
                {
                    KeepAliveIconState.AudioPlaying => _iconIdle,    // Gray  — real audio flowing
                    KeepAliveIconState.NoDevice     => _iconInactive, // Orange — no device / error
                    _ => _iconActive                                  // Blue  — silence keepalive active
                };
        }, null);
    }

    // ── Menu event handlers ────────────────────────────────────────

    private void OnToggleKeepAlive(object? sender, EventArgs e)
    {
        _keepAliveEnabled = !_keepAliveEnabled;
        _keepAliveItem.Checked = _keepAliveEnabled;

        if (_keepAliveEnabled)
        {
            _engine.Start();
            _pauseItem.Text = "暂停";
        }
        else
        {
            _engine.Stop();
        }
    }

    private void OnTogglePause(object? sender, EventArgs e)
    {
        if (_engine.IsPaused)
        {
            _engine.Resume();
            _pauseItem.Text = "暂停";
        }
        else
        {
            _engine.Pause();
            _pauseItem.Text = "恢复";
        }
    }

    private void OnToggleAutoStart(object? sender, EventArgs e)
    {
        bool enabled = AutoStartHelper.Toggle();
        _autoStartItem.Checked = enabled;
    }

    private void OnOpenLogFolder(object? sender, EventArgs e)
    {
        try
        {
            string logDir = Logger.GetLogDirectory();
            Process.Start(new ProcessStartInfo
            {
                FileName = logDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Log($"打开日志目录失败：{ex.Message}");
        }
    }

    private void OnExit(object? sender, EventArgs e)
    {
        _notifyIcon.Visible = false;
        _engine.Dispose();
        Application.Exit();
    }

    // ── Icon generation ────────────────────────────────────────────

    /// <summary>
    /// Create a 16×16 circular tray icon with a "B" letter.
    /// </summary>
    private static Icon CreateIcon(Color color)
    {
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Filled circle
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 2, 2, 12, 12);

        // White outline
        using var pen = new Pen(Color.White, 1.2f);
        g.DrawEllipse(pen, 2, 2, 12, 12);

        // "B" for Bluetooth
        using var font = new Font("Segoe UI", 7f, FontStyle.Bold);
        var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString("B", font, Brushes.White, new RectangleF(0, 0, 16, 16), sf);

        IntPtr handle = bmp.GetHicon();
        try
        {
            var icon = Icon.FromHandle(handle);
            var cloned = (Icon)icon.Clone();
            icon.Dispose();
            return cloned;
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    // ── Dispose ────────────────────────────────────────────────────

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _engine.Dispose();

        _iconActive.Dispose();
        _iconIdle.Dispose();
        _iconPaused.Dispose();
        _iconInactive.Dispose();
    }
}
