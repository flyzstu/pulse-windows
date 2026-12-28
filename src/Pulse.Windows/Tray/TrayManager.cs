using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Pulse.Core.Realtime;
using Pulse.Windows.Services;

namespace Pulse.Windows.Tray;

/// <summary>
/// Pure Win32 Shell_NotifyIconW + WPF ContextMenu tray manager (zero WinForms dependency).
/// Automatically re-registers the tray icon if Explorer restarts (TaskbarCreated).
/// </summary>
public sealed class TrayManager : IDisposable
{
    private const int WmTrayCallback = 0x8000 + 1; // WM_APP + 1
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint TrayIconId = 1;

    private readonly PulseRuntime _runtime;
    private readonly UpdateService _updateService;
    private readonly HwndSource _sink;
    private readonly uint _taskbarCreatedMsg;

    private readonly ContextMenu _menu;
    private readonly MenuItem _statusItem;
    private readonly MenuItem _copyOtpItem;
    private readonly MenuItem _pauseItem;
    private readonly MenuItem _updateItem;

    private IntPtr _currentIconHandle;
    private bool _iconAdded;
    private bool _disposed;

    public event Action? ToggleFlyoutRequested;
    public event Action? OpenSettingsRequested;
    public event Action? CheckUpdateRequested;
    public event Action? ExitRequested;

    public TrayManager(PulseRuntime runtime, UpdateService updateService)
    {
        _runtime = runtime;
        _updateService = updateService;
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");

        var parameters = new HwndSourceParameters("PulseWindowsTraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _sink = new HwndSource(parameters);
        _sink.AddHook(WndProc);

        _menu = new ContextMenu();
        _statusItem = new MenuItem { Header = "Pulse · 未连接", IsEnabled = false };
        _copyOtpItem = new MenuItem { Header = "暂无最近验证码", IsEnabled = false };
        _copyOtpItem.Click += (_, _) => _ = _runtime.CopyLatestOtpAsync(showFeedback: true);

        var openHistoryItem = new MenuItem { Header = "打开消息历史" };
        openHistoryItem.Click += (_, _) => ToggleFlyoutRequested?.Invoke();

        var openWebItem = new MenuItem { Header = "打开 Web 控制台" };
        openWebItem.Click += (_, _) => _runtime.OpenWebConsole();

        _pauseItem = new MenuItem { Header = "暂停弹窗 1 小时" };
        _pauseItem.Click += OnTogglePause;

        var reconnectItem = new MenuItem { Header = "立即重连" };
        reconnectItem.Click += (_, _) => _runtime.ForceReconnect();

        var settingsItem = new MenuItem { Header = "设置..." };
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _updateItem = new MenuItem { Header = $"检查更新 (v{UpdateService.CurrentVersion})" };
        _updateItem.Click += (_, _) => CheckUpdateRequested?.Invoke();

        var exitItem = new MenuItem { Header = "退出 Pulse" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(_copyOtpItem);
        _menu.Items.Add(openHistoryItem);
        _menu.Items.Add(openWebItem);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(reconnectItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(exitItem);

        _runtime.StateUpdated += RefreshUi;
        _updateService.UpdateFound += OnUpdateFound;
        RefreshUi();
    }

    private void OnUpdateFound(Pulse.Core.Updates.UpdateCheckResult result)
    {
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            _updateItem.Header = $"发现新版本 {result.LatestVersion} · 点击升级";
        });
    }

    private void OnTogglePause(object sender, RoutedEventArgs e)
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
        if (_disposed) return;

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

        _statusItem.Header = $"Pulse · {stateText}";

        if (!string.IsNullOrEmpty(_runtime.LatestOtp))
        {
            _copyOtpItem.Header = $"复制最新验证码 ({_runtime.LatestOtp})";
            _copyOtpItem.IsEnabled = true;
        }
        else
        {
            _copyOtpItem.Header = "暂无最近验证码";
            _copyOtpItem.IsEnabled = false;
        }

        _pauseItem.Header = paused ? "恢复通知弹窗" : "暂停弹窗 1 小时";

        var nextIcon = TrayIconHelper.CreateStatusIconHandle(_runtime.ConnectionState, paused);
        var prevIcon = _currentIconHandle;
        _currentIconHandle = nextIcon;

        UpsertTrayIcon($"Pulse Windows ({stateText})", nextIcon);
        TrayIconHelper.DestroyIconHandle(prevIcon);
    }

    private void UpsertTrayIcon(string tooltip, IntPtr hIcon)
    {
        var nid = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _sink.Handle,
            uID = TrayIconId,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = hIcon,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip,
        };

        if (!_iconAdded)
        {
            _iconAdded = Shell_NotifyIcon(NimAdd, ref nid);
        }
        else
        {
            if (!Shell_NotifyIcon(NimModify, ref nid))
            {
                _iconAdded = Shell_NotifyIcon(NimAdd, ref nid);
            }
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            _iconAdded = false;
            RefreshUi();
            return IntPtr.Zero;
        }

        if (msg == WmTrayCallback)
        {
            var mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WmLButtonUp)
            {
                handled = true;
                ToggleFlyoutRequested?.Invoke();
            }
            else if (mouseMsg == WmRButtonUp || mouseMsg == WmContextMenu)
            {
                handled = true;
                ShowContextMenu();
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        SetForegroundWindow(_sink.Handle);
        _menu.Placement = PlacementMode.MousePoint;
        _menu.IsOpen = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _runtime.StateUpdated -= RefreshUi;
        _updateService.UpdateFound -= OnUpdateFound;

        if (_iconAdded)
        {
            var nid = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _sink.Handle,
                uID = TrayIconId,
            };
            Shell_NotifyIcon(NimDelete, ref nid);
            _iconAdded = false;
        }

        TrayIconHelper.DestroyIconHandle(_currentIconHandle);
        _currentIconHandle = IntPtr.Zero;

        _sink.RemoveHook(WndProc);
        _sink.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
