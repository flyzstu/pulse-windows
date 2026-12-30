using System.Windows;
using System.Windows.Controls;
using Pulse.Core.Models;
using Pulse.Core.Otp;
using Pulse.Core.Updates;
using Pulse.Windows.Services;

namespace Pulse.Windows.Views;

public partial class SettingsWindow : Window
{
    private readonly PulseRuntime _runtime;
    private readonly UpdateService _updateService;
    private UpdateCheckResult? _pendingUpdate;

    public SettingsWindow(PulseRuntime runtime, UpdateService updateService)
    {
        InitializeComponent();
        _runtime = runtime;
        _updateService = updateService;
        _runtime.StateUpdated += RefreshAccountState;
        _updateService.UpdateFound += OnUpdateFound;

        var flavor = UpdateService.IsStandaloneBuild ? "standalone" : "lite";
        VersionText.Text = $"当前版本：v{UpdateService.CurrentVersion} ({flavor})";
        LoadFromSettings();
    }

    private void OnUpdateFound(UpdateCheckResult result)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _pendingUpdate = result;
            UpdateStatusText.Text = $"发现新版本 {result.LatestVersion}，可一键升级";
            UpdateActionBtn.Content = $"立即升级 {result.LatestVersion}";
            UpdateActionBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
            UpdateActionBtn.Foreground = System.Windows.Media.Brushes.White;
        });
    }

    public void LoadFromSettings()
    {
        var s = _runtime.Settings;
        ServerUrlBox.Text = s.ServerUrl;
        OnlyOtpCheck.IsChecked = s.OnlyOtpNotifications;
        AutoCopyCheck.IsChecked = s.AutoCopyOtp;
        AutoCopyChannelsBox.Text = string.Join(", ", s.AutoCopyChannels);
        AutoCopyTagsBox.Text = string.Join(", ", s.AutoCopyTags);
        CustomExtractPatternsBox.Text = string.Join(Environment.NewLine, s.CustomExtractPatterns);
        HotkeyCheck.IsChecked = s.EnableGlobalHotkey;
        EnabledChannelsBox.Text = string.Join(", ", s.EnabledChannels);
        EnabledTagsBox.Text = string.Join(", ", s.EnabledTags);
        MutedTagsBox.Text = string.Join(", ", s.MutedTags);
        StartupCheck.IsChecked = s.LaunchAtStartup || StartupManager.IsLaunchAtStartupEnabled();

        foreach (ComboBoxItem item in MinPriorityBox.Items)
        {
            if (string.Equals(item.Content?.ToString(), s.MinPriority, StringComparison.OrdinalIgnoreCase))
            {
                MinPriorityBox.SelectedItem = item;
                break;
            }
        }

        if (MinPriorityBox.SelectedItem is null)
        {
            MinPriorityBox.SelectedIndex = 0;
        }

        RefreshAccountState();
    }

    private void RefreshAccountState()
    {
        AccountStatusText.Text = _runtime.IsLoggedIn
            ? $"已登录 · {_runtime.Settings.ServerUrl} · 状态: {_runtime.ConnectionState}"
            : (_runtime.LastError ?? "未登录，请输入 Pulse 地址并通过 OIDC 或 Token 登录");

        LogoutBtn.IsEnabled = _runtime.IsLoggedIn;

        if (_runtime.Channels.Count > 0)
        {
            AvailableChannelsHint.Text = "服务端可用频道：" + string.Join(", ", _runtime.Channels.Select(c => c.Slug));
        }
        else
        {
            AvailableChannelsHint.Text = "登录后自动显示服务端可用频道列表";
        }

        if (_runtime.Tags.Count > 0)
        {
            AvailableTagsHint.Text = "服务端可用标签：" + string.Join(", ", _runtime.Tags.Take(12).Select(t => $"#{t.Tag}"));
        }
        else
        {
            AvailableTagsHint.Text = "登录后自动显示服务端可用标签（如 #sms, #otp）";
        }
    }

    private async void OnOidcLoginClick(object sender, RoutedEventArgs e)
    {
        AuthFeedbackText.Text = "";
        OidcLoginBtn.IsEnabled = false;
        try
        {
            AuthFeedbackText.Foreground = System.Windows.Media.Brushes.SteelBlue;
            AuthFeedbackText.Text = "已打开浏览器登录，请在浏览器中完成 SSO 认证...";

            var error = await _runtime.StartOidcBrowserLoginAsync(ServerUrlBox.Text);
            if (error is not null)
            {
                AuthFeedbackText.Foreground = System.Windows.Media.Brushes.Crimson;
                AuthFeedbackText.Text = error;
            }
            else
            {
                AuthFeedbackText.Foreground = System.Windows.Media.Brushes.ForestGreen;
                AuthFeedbackText.Text = "OIDC 登录成功，实时推送已启动。";
                RefreshAccountState();
            }
        }
        catch (Exception ex)
        {
            AuthFeedbackText.Foreground = System.Windows.Media.Brushes.Crimson;
            AuthFeedbackText.Text = ex.Message;
        }
        finally
        {
            OidcLoginBtn.IsEnabled = true;
        }
    }

    private async void OnTokenLoginClick(object sender, RoutedEventArgs e)
    {
        AuthFeedbackText.Foreground = System.Windows.Media.Brushes.Crimson;
        AuthFeedbackText.Text = "";

        var token = TokenBox.Password;
        if (string.IsNullOrWhiteSpace(token))
        {
            AuthFeedbackText.Text = "请先粘贴 Session Token";
            return;
        }

        var error = await _runtime.LoginWithTokenAsync(ServerUrlBox.Text, token);
        if (error is not null)
        {
            AuthFeedbackText.Text = error;
            return;
        }

        TokenBox.Clear();
        AuthFeedbackText.Foreground = System.Windows.Media.Brushes.ForestGreen;
        AuthFeedbackText.Text = "登录成功，实时推送已启动。";
        RefreshAccountState();
    }

    private async void OnLogoutClick(object sender, RoutedEventArgs e)
    {
        await _runtime.LogoutAsync();
        AuthFeedbackText.Foreground = System.Windows.Media.Brushes.SteelBlue;
        AuthFeedbackText.Text = "已退出登录并清除本地会话凭据。";
        RefreshAccountState();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var customPatterns = ParseLines(CustomExtractPatternsBox.Text);
        for (var i = 0; i < customPatterns.Count; i++)
        {
            var err = OtpExtractor.ValidatePattern(customPatterns[i]);
            if (err is not null)
            {
                SaveFeedbackText.Foreground = System.Windows.Media.Brushes.Crimson;
                SaveFeedbackText.Text = $"第 {i + 1} 条正则语法错误：{err}";
                return;
            }
        }

        var updated = new AppSettings
        {
            ServerUrl = ServerUrlBox.Text.Trim().TrimEnd('/'),
            InstallationId = _runtime.Settings.InstallationId,
            LastSequence = _runtime.Settings.LastSequence,
            EnabledChannels = ParseCsv(EnabledChannelsBox.Text),
            EnabledTags = ParseTagsCsv(EnabledTagsBox.Text),
            MutedTags = ParseTagsCsv(MutedTagsBox.Text),
            MinPriority = (MinPriorityBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "low",
            OnlyOtpNotifications = OnlyOtpCheck.IsChecked == true,
            AutoCopyOtp = AutoCopyCheck.IsChecked == true,
            AutoCopyChannels = ParseCsv(AutoCopyChannelsBox.Text),
            AutoCopyTags = ParseTagsCsv(AutoCopyTagsBox.Text),
            CustomExtractPatterns = customPatterns,
            AutoCopyMaxAgeSeconds = _runtime.Settings.AutoCopyMaxAgeSeconds,
            LaunchAtStartup = StartupCheck.IsChecked == true,
            EnableGlobalHotkey = HotkeyCheck.IsChecked == true,
            NotificationsPausedUntil = _runtime.Settings.NotificationsPausedUntil,
        };

        _runtime.SaveSettings(updated);
        SaveFeedbackText.Foreground = System.Windows.Media.Brushes.ForestGreen;
        SaveFeedbackText.Text = "设置已保存";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private async void OnUpdateActionClick(object sender, RoutedEventArgs e)
    {
        UpdateActionBtn.IsEnabled = false;
        try
        {
            if (_pendingUpdate is { HasUpdate: true } ready)
            {
                var err = await _updateService.DownloadAndInstallAsync(
                    ready,
                    status => Dispatcher.InvokeAsync(() => UpdateStatusText.Text = status));
                if (err is not null)
                {
                    UpdateStatusText.Text = err;
                }
                return;
            }

            UpdateStatusText.Text = "正在检查 GitHub 最新版本...";
            var result = await _updateService.CheckForUpdatesAsync();
            if (result.HasUpdate)
            {
                OnUpdateFound(result);
            }
            else
            {
                UpdateStatusText.Text = $"已是最新版本（v{UpdateService.CurrentVersion}）";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"检查更新失败：{ex.Message}";
        }
        finally
        {
            UpdateActionBtn.IsEnabled = true;
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Keep tray app alive; hide instead of closing unless shutting down.
        if (System.Windows.Application.Current?.ShutdownMode == ShutdownMode.OnExplicitShutdown)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private static List<string> ParseCsv(string raw) =>
        raw.Split(new[] { ',', '，', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<string> ParseTagsCsv(string raw) =>
        raw.Split(new[] { ',', '，', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.TrimStart('#').Trim().ToLowerInvariant())
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<string> ParseLines(string raw) =>
        raw.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrEmpty(line))
            .ToList();
}
