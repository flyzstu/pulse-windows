using System.Windows;
using Pulse.Windows.Services;
using Pulse.Windows.Tray;
using Pulse.Windows.Views;

namespace Pulse.Windows;

public partial class App : System.Windows.Application
{
    private SingleInstanceIpc? _ipc;
    private ToastService? _toastService;
    private GlobalHotkeyService? _hotkeyService;
    private PulseRuntime? _runtime;
    private UpdateService? _updateService;
    private TrayManager? _trayManager;
    private FlyoutWindow? _flyoutWindow;
    private SettingsWindow? _settingsWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _ipc = new SingleInstanceIpc();
        if (!_ipc.TryAcquirePrimary())
        {
            // Forward OIDC callback URI (pulse://auth/callback?code=...) or show signal to primary instance.
            var arg = e.Args.FirstOrDefault() ?? "SHOW_FLYOUT";
            SingleInstanceIpc.ForwardToPrimary(arg);
            Shutdown();
            return;
        }

        StartupManager.RegisterCustomUrlScheme();

        var settingsStore = new SettingsStore();
        var secretStore = new SecretStore(settingsStore.DataDirectory);
        _toastService = new ToastService();
        _hotkeyService = new GlobalHotkeyService();
        _runtime = new PulseRuntime(settingsStore, secretStore, _toastService, _hotkeyService);
        _updateService = new UpdateService(() => Dispatcher.InvokeAsync(() => _ = ExitGracefullyAsync()));
        _updateService.UpdateFound += result =>
        {
            _toastService.ShowSimpleToast(
                $"发现 Pulse Windows {result.LatestVersion}",
                "右键托盘图标或打开设置即可一键 MSI 升级");
        };

        _flyoutWindow = new FlyoutWindow(_runtime, OpenSettings);
        _settingsWindow = new SettingsWindow(_runtime, _updateService);

        _trayManager = new TrayManager(_runtime, _updateService);
        _trayManager.ToggleFlyoutRequested += ToggleFlyout;
        _trayManager.OpenSettingsRequested += OpenSettings;
        _trayManager.CheckUpdateRequested += () => _ = CheckUpdateFromTrayAsync();
        _trayManager.ExitRequested += () => _ = ExitGracefullyAsync();

        _ipc.MessageReceived += msg => Dispatcher.InvokeAsync(() => _ = HandleIpcMessageAsync(msg));

        // If launched directly via pulse://auth/callback?code=...
        var startupUri = e.Args.FirstOrDefault(a => a.StartsWith("pulse://", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(startupUri))
        {
            await HandleIpcMessageAsync(startupUri);
        }

        await _runtime.StartAsync();

        if (!_runtime.IsLoggedIn)
        {
            OpenSettings();
        }

        // Silent background update check 15s after launch.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            try
            {
                if (_updateService is not null)
                {
                    await _updateService.CheckForUpdatesAsync();
                }
            }
            catch
            {
                // Ignore transient network errors on background update check.
            }
        });
    }

    private async Task CheckUpdateFromTrayAsync()
    {
        if (_updateService is null) return;

        if (_updateService.LatestResult is { HasUpdate: true } pending)
        {
            OpenSettings();
            var err = await _updateService.DownloadAndInstallAsync(pending);
            if (err is not null)
            {
                _toastService?.ShowSimpleToast("更新失败", err);
            }
            return;
        }

        try
        {
            var res = await _updateService.CheckForUpdatesAsync();
            if (res.HasUpdate)
            {
                OpenSettings();
            }
            else
            {
                _toastService?.ShowSimpleToast("已是最新版本", $"当前版本 v{UpdateService.CurrentVersion} 已是最新");
            }
        }
        catch (Exception ex)
        {
            _toastService?.ShowSimpleToast("检查更新失败", ex.Message);
        }
    }

    private async Task HandleIpcMessageAsync(string message)
    {
        if (_runtime is null) return;

        if (message.StartsWith("pulse://", StringComparison.OrdinalIgnoreCase))
        {
            var error = await _runtime.CompleteOidcHandoffUriAsync(message);
            if (error is null)
            {
                _toastService?.ShowSimpleToast("Pulse 登录成功", "已连接服务器，实时通知与验证码自动复制已就绪");
                _settingsWindow?.LoadFromSettings();
            }
            else
            {
                _toastService?.ShowSimpleToast("Pulse 登录失败", error);
                OpenSettings();
            }

            return;
        }

        if (message == "SHOW_FLYOUT")
        {
            ToggleFlyout();
        }
    }

    private void ToggleFlyout()
    {
        if (_flyoutWindow is null) return;
        if (_flyoutWindow.IsVisible)
        {
            _flyoutWindow.Hide();
        }
        else
        {
            _flyoutWindow.ShowNearTray();
        }
    }

    private void OpenSettings()
    {
        if (_settingsWindow is null) return;
        _settingsWindow.LoadFromSettings();
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private async Task ExitGracefullyAsync()
    {
        _trayManager?.Dispose();
        _updateService?.Dispose();
        _hotkeyService?.Dispose();
        _toastService?.Dispose();
        if (_runtime is not null)
        {
            await _runtime.DisposeAsync();
        }
        _ipc?.Dispose();

        ShutdownMode = ShutdownMode.OnLastWindowClose;
        Shutdown();
    }
}
