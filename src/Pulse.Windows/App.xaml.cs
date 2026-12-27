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

        _flyoutWindow = new FlyoutWindow(_runtime, OpenSettings);
        _settingsWindow = new SettingsWindow(_runtime);

        _trayManager = new TrayManager(_runtime);
        _trayManager.ToggleFlyoutRequested += ToggleFlyout;
        _trayManager.OpenSettingsRequested += OpenSettings;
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
