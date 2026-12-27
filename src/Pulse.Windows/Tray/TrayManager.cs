using System.Drawing;
using Pulse.Core.Realtime;
using Pulse.Windows.Services;
using Forms = System.Windows.Forms;

namespace Pulse.Windows.Tray;

public sealed class TrayManager : IDisposable
{
    private readonly PulseRuntime _runtime;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _statusItem;
    private readonly Forms.ToolStripMenuItem _copyOtpItem;
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private Icon? _currentIcon;

    public event Action? ToggleFlyoutRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;

    public TrayManager(PulseRuntime runtime)
    {
        _runtime = runtime;
        _menu = new Forms.ContextMenuStrip();

        _statusItem = new Forms.ToolStripMenuItem("Pulse · 未连接") { Enabled = false };
        _copyOtpItem = new Forms.ToolStripMenuItem("复制最新验证码", null, (_, _) => _ = _runtime.CopyLatestOtpAsync(showFeedback: true));
        _pauseItem = new Forms.ToolStripMenuItem("暂停弹窗 1 小时", null, OnTogglePause);

        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_copyOtpItem);
        _menu.Items.Add(new Forms.ToolStripMenuItem("打开消息历史", null, (_, _) => ToggleFlyoutRequested?.Invoke()));
        _menu.Items.Add(new Forms.ToolStripMenuItem("打开 Web 控制台", null, (_, _) => _runtime.OpenWebConsole()));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(new Forms.ToolStripMenuItem("立即重连", null, (_, _) => _runtime.ForceReconnect()));
        _menu.Items.Add(new Forms.ToolStripMenuItem("设置...", null, (_, _) => OpenSettingsRequested?.Invoke()));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(new Forms.ToolStripMenuItem("退出 Pulse", null, (_, _) => ExitRequested?.Invoke()));

        _currentIcon = TrayIconHelper.CreateStatusIcon(ConnectionState.Disconnected, paused: false);
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _currentIcon,
            Text = "Pulse Windows",
            Visible = true,
            ContextMenuStrip = _menu,
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                ToggleFlyoutRequested?.Invoke();
            }
        };

        _runtime.StateUpdated += RefreshUi;
        RefreshUi();
    }

    private void OnTogglePause(object? sender, EventArgs e)
    {
        if (_runtime.Settings.AreNotificationsPaused(DateTimeOffset.UtcNow))
        {
            _runtime.PauseNotifications(null);
        }
        else
        {
            _runtime.PauseNotifications(TimeSpan.FromHours(1));
        }
    }

    public void RefreshUi()
    {
        var paused = _runtime.Settings.AreNotificationsPaused(DateTimeOffset.UtcNow);
        var stateText = !_runtime.IsLoggedIn
            ? "未登录"
            : _runtime.ConnectionState switch
            {
                ConnectionState.Connected => paused ? "已连接（已静音）" : "已连接",
                ConnectionState.Connecting => "连接中...",
                ConnectionState.Reconnecting => "重连中...",
                ConnectionState.AuthFailed => "登录失效",
                _ => "未连接",
            };

        _statusItem.Text = $"Pulse · {stateText}";
        _notifyIcon.Text = $"Pulse Windows ({stateText})";

        if (!string.IsNullOrEmpty(_runtime.LatestOtp))
        {
            _copyOtpItem.Text = $"复制最新验证码 ({_runtime.LatestOtp})";
            _copyOtpItem.Enabled = true;
        }
        else
        {
            _copyOtpItem.Text = "暂无最近验证码";
            _copyOtpItem.Enabled = false;
        }

        _pauseItem.Text = paused ? "恢复通知弹窗" : "暂停弹窗 1 小时";

        var nextIcon = TrayIconHelper.CreateStatusIcon(_runtime.ConnectionState, paused);
        var prevIcon = _currentIcon;
        _currentIcon = nextIcon;
        _notifyIcon.Icon = nextIcon;
        prevIcon?.Dispose();
    }

    public void Dispose()
    {
        _runtime.StateUpdated -= RefreshUi;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
    }
}
