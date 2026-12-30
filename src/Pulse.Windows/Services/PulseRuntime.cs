using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using Microsoft.Win32;
using Pulse.Core.Api;
using Pulse.Core.Models;
using Pulse.Core.Otp;
using Pulse.Core.Realtime;
using Pulse.Core.Sync;
using WpfApplication = System.Windows.Application;

namespace Pulse.Windows.Services;

public sealed record MessageViewItem(
    string Id,
    string Channel,
    string Title,
    string Body,
    string Priority,
    string Status,
    IReadOnlyList<string> Tags,
    string? ExtractedOtp,
    DateTimeOffset? CreatedAtLocal)
{
    public bool IsUnread => string.Equals(Status, "unread", StringComparison.OrdinalIgnoreCase);
    public bool HasOtp => !string.IsNullOrEmpty(ExtractedOtp);
    public string TagsLabel => Tags.Count == 0 ? "" : string.Join(" ", Tags.Take(3).Select(t => $"#{t}"));
    public string TimeLabel => CreatedAtLocal?.ToString("MM-dd HH:mm") ?? "";
    public string BodyPreview
    {
        get
        {
            var single = (Body ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return single.Length <= 120 ? single : single[..120] + "…";
        }
    }

    public static MessageViewItem From(PulseMessage m, IReadOnlyList<string>? customExtractPatterns = null) => new(
        Id: m.Id,
        Channel: string.IsNullOrWhiteSpace(m.Channel) ? "general" : m.Channel,
        Title: m.Title,
        Body: m.Body ?? "",
        Priority: m.Priority,
        Status: m.Status,
        Tags: m.Tags ?? Array.Empty<string>(),
        ExtractedOtp: OtpExtractor.Extract(m.Title, m.Body, customExtractPatterns),
        CreatedAtLocal: m.CreatedAtUtc?.ToLocalTime());
}

/// <summary>
/// Central runtime orchestrating PulseApiClient, RealtimeClient, Deduper, ToastService, Clipboard, and Message list.
/// </summary>
public sealed class PulseRuntime : IAsyncDisposable
{
    private const int MaxCachedMessages = 80;

    private readonly SettingsStore _settingsStore;
    private readonly SecretStore _secretStore;
    private readonly ToastService _toastService;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly NotificationDeduper _deduper = new(500);

    private readonly PulseApiClient _api;
    private readonly RealtimeClient _realtime;
    private DateTimeOffset _lastDeviceRegisteredUtc = DateTimeOffset.MinValue;

    private string? _sessionToken;
    private bool _systemEventsHooked;
    private CancellationTokenSource? _oidcLoginCts;

    public AppSettings Settings { get; private set; }
    public ConnectionState ConnectionState => _realtime.State;
    public string? LastError { get; private set; }
    public string? LatestOtp { get; private set; }
    public string? LatestOtpMessageId { get; private set; }
    public bool IsLoggedIn => !string.IsNullOrWhiteSpace(_sessionToken) && !string.IsNullOrWhiteSpace(Settings.ServerUrl);

    public ObservableCollection<MessageViewItem> Messages { get; } = new();
    public ObservableCollection<PulseChannel> Channels { get; } = new();
    public ObservableCollection<TagSummary> Tags { get; } = new();

    public event Action? StateUpdated;

    public PulseRuntime(
        SettingsStore settingsStore,
        SecretStore secretStore,
        ToastService toastService,
        GlobalHotkeyService hotkeyService)
    {
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _toastService = toastService;
        _hotkeyService = hotkeyService;

        Settings = _settingsStore.Load();
        _sessionToken = _secretStore.LoadSessionToken();

        _api = new PulseApiClient(
            () => Settings.ServerUrl,
            () => IsLoggedIn ? PulseApiClient.CreateCredentials(Settings.ServerUrl, _sessionToken!) : null);

        _realtime = new RealtimeClient(
            _api,
            () => Settings.ServerUrl,
            () => Settings.LastSequence,
            seq =>
            {
                Settings.LastSequence = seq;
                _settingsStore.Save(Settings);
            });

        _realtime.StateChanged += OnRealtimeStateChanged;
        _realtime.EventReceived += OnWsEventReceived;
        _realtime.ResyncRequested += seq => { _ = RefreshMessagesAsync(); };

        _toastService.CopyOtpClicked += OnToastCopyOtpClicked;
        _toastService.MarkReadClicked += id => _ = MarkReadAsync(id);
        _toastService.OpenMessageClicked += OpenMessageInBrowser;
        _hotkeyService.HotkeyPressed += () => _ = CopyLatestOtpAsync(showFeedback: true);
    }

    public async Task StartAsync()
    {
        HookSystemEvents();
        _hotkeyService.SetEnabled(Settings.EnableGlobalHotkey);

        if (!IsLoggedIn)
        {
            NotifyStateUpdated();
            return;
        }

        await ConnectAndSyncAsync();
    }

    public async Task ConnectAndSyncAsync()
    {
        if (!IsLoggedIn)
        {
            return;
        }

        try
        {
            var valid = await _api.VerifySessionAsync();
            if (!valid)
            {
                LastError = "登录已失效，请重新登录";
                NotifyStateUpdated();
                return;
            }

            LastError = null;
            _ = RegisterThisDeviceAsync();
            await RefreshChannelsAsync();
            await RefreshMessagesAsync(seedDeduperOnly: true);
            _realtime.Start();
            NotifyStateUpdated();
        }
        catch (PulseException ex)
        {
            LastError = ex.UserMessage;
            _realtime.Start(); // Still start realtime loop so it recovers automatically when network returns.
            NotifyStateUpdated();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _realtime.Start();
            NotifyStateUpdated();
        }
    }

    public async Task<string?> LoginWithTokenAsync(string serverUrl, string sessionToken)
    {
        var normalized = PulseApiClient.NormalizeBaseUrl(serverUrl);
        try
        {
            // Validate URL format early.
            _ = PulseApiClient.OriginOf(normalized);

            Settings.ServerUrl = normalized;
            var ok = await _api.VerifySessionAsync(sessionToken.Trim());
            if (!ok)
            {
                return "会话令牌无效或已过期";
            }

            _sessionToken = sessionToken.Trim();
            _secretStore.SaveSessionToken(_sessionToken);
            Settings.LastSequence = 0;
            _settingsStore.Save(Settings);
            _deduper.Clear();

            await _realtime.StopAsync();
            await ConnectAndSyncAsync();
            return null;
        }
        catch (PulseException ex)
        {
            return ex.UserMessage;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<string?> StartOidcBrowserLoginAsync(string serverUrl)
    {
        var normalized = PulseApiClient.NormalizeBaseUrl(serverUrl);
        _ = PulseApiClient.OriginOf(normalized);
        Settings.ServerUrl = normalized;
        _settingsStore.Save(Settings);

        _oidcLoginCts?.Cancel();
        _oidcLoginCts?.Dispose();
        _oidcLoginCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = _oidcLoginCts.Token;

        using var loopback = new LoopbackAuthServer();
        var loginUrl = _api.BuildOidcDesktopHandoffUrl(loopback.CallbackUri);
        OpenUrl(loginUrl);

        try
        {
            var code = await loopback.WaitForCodeAsync(ct);
            var token = await _api.ExchangeHandoffAsync(code, ct);
            var err = await LoginWithTokenAsync(normalized, token);
            if (err is null)
            {
                _toastService.ShowSimpleToast("Pulse 登录成功", "已连接服务器，实时通知与验证码自动复制已就绪");
            }
            return err;
        }
        catch (OperationCanceledException)
        {
            return "登录已超时或被取消，请重试";
        }
        catch (PulseException ex)
        {
            return ex.UserMessage;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<string?> CompleteOidcHandoffUriAsync(string rawUri)
    {
        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "pulse", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var code = ParseQueryParam(uri.Query, "code");
        if (string.IsNullOrWhiteSpace(code))
        {
            return "登录回调缺少 code 参数";
        }

        if (string.IsNullOrWhiteSpace(Settings.ServerUrl))
        {
            return "未配置服务器地址，无法完成登录";
        }

        try
        {
            var token = await _api.ExchangeHandoffAsync(code);
            return await LoginWithTokenAsync(Settings.ServerUrl, token);
        }
        catch (PulseException ex)
        {
            return ex.UserMessage;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task LogoutAsync()
    {
        try
        {
            if (IsLoggedIn)
            {
                await _api.LogoutAsync();
            }
        }
        catch
        {
            // Best-effort remote revoke.
        }

        await _realtime.StopAsync();
        _sessionToken = null;
        _secretStore.ClearSessionToken();
        Settings.LastSequence = 0;
        _settingsStore.Save(Settings);
        _deduper.Clear();
        LatestOtp = null;
        LatestOtpMessageId = null;

        RunOnUi(() =>
        {
            Messages.Clear();
            Channels.Clear();
            Tags.Clear();
        });

        NotifyStateUpdated();
    }

    public void SaveSettings(AppSettings updated)
    {
        Settings = updated;
        _settingsStore.Save(Settings);
        StartupManager.SetLaunchAtStartup(Settings.LaunchAtStartup);
        _hotkeyService.SetEnabled(Settings.EnableGlobalHotkey);
        ReevaluateCachedMessages();
        NotifyStateUpdated();
    }

    private void ReevaluateCachedMessages()
    {
        var patterns = Settings.CustomExtractPatterns;
        RunOnUi(() =>
        {
            for (var i = 0; i < Messages.Count; i++)
            {
                var cur = Messages[i];
                var nextOtp = OtpExtractor.Extract(cur.Title, cur.Body, patterns);
                if (!string.Equals(cur.ExtractedOtp, nextOtp, StringComparison.Ordinal))
                {
                    Messages[i] = cur with { ExtractedOtp = nextOtp };
                }
            }
        });
    }

    public void PauseNotifications(TimeSpan? duration)
    {
        Settings.NotificationsPausedUntil = duration.HasValue ? DateTimeOffset.UtcNow.Add(duration.Value) : null;
        _settingsStore.Save(Settings);
        NotifyStateUpdated();
    }

    public void ForceReconnect()
    {
        if (!IsLoggedIn) return;
        _realtime.ForceReconnect();
        _ = RefreshMessagesAsync();
    }

    public async Task RefreshChannelsAsync()
    {
        if (!IsLoggedIn) return;
        try
        {
            var channels = await _api.FetchChannelsAsync();
            IReadOnlyList<TagSummary> tags;
            try
            {
                tags = await _api.FetchTagsAsync();
            }
            catch
            {
                tags = Array.Empty<TagSummary>();
            }

            RunOnUi(() =>
            {
                Channels.Clear();
                foreach (var ch in channels)
                {
                    Channels.Add(ch);
                }

                Tags.Clear();
                foreach (var tag in tags)
                {
                    Tags.Add(tag);
                }
            });
            NotifyStateUpdated();
        }
        catch
        {
            // Keep cached list on transient error.
        }
    }

    public async Task RefreshMessagesAsync(bool seedDeduperOnly = false)
    {
        if (!IsLoggedIn) return;
        try
        {
            var page = await _api.FetchMessagesAsync(limit: 50);
            foreach (var msg in page.Messages)
            {
                if (seedDeduperOnly)
                {
                    _deduper.TryMarkSeen(msg.Id);
                }
            }

            var latestWithOtp = page.Messages
                .Select(m => (Message: m, Otp: OtpExtractor.Extract(m.Title, m.Body, Settings.CustomExtractPatterns)))
                .FirstOrDefault(x => x.Otp is not null);
            if (latestWithOtp.Otp is not null && string.IsNullOrEmpty(LatestOtp))
            {
                LatestOtp = latestWithOtp.Otp;
                LatestOtpMessageId = latestWithOtp.Message.Id;
            }

            RunOnUi(() =>
            {
                Messages.Clear();
                foreach (var m in page.Messages)
                {
                    Messages.Add(MessageViewItem.From(m, Settings.CustomExtractPatterns));
                }
            });

            NotifyStateUpdated();
        }
        catch
        {
            // Ignore transient refresh error.
        }
    }

    public async Task MarkReadAsync(string messageId)
    {
        if (!IsLoggedIn || string.IsNullOrWhiteSpace(messageId)) return;
        try
        {
            var updated = await _api.MarkMessageReadAsync(messageId);
            _toastService.RemoveToastForMessage(messageId);
            UpsertMessageInUi(updated);
        }
        catch
        {
            // Keep UI state unchanged on error.
        }
    }

    public async Task MarkAllReadAsync(string? channel = null)
    {
        if (!IsLoggedIn) return;
        try
        {
            await _api.MarkAllReadAsync(channel);
            await RefreshMessagesAsync(seedDeduperOnly: true);
        }
        catch
        {
            // Ignore transient failure.
        }
    }

    public async Task<bool> CopyLatestOtpAsync(bool showFeedback = false)
    {
        if (string.IsNullOrEmpty(LatestOtp))
        {
            return false;
        }

        var ok = await ClipboardHelper.TrySetTextAsync(LatestOtp);
        if (ok && showFeedback)
        {
            _toastService.ShowSimpleToast("已复制验证码", $"验证码 {LatestOtp} 已写入剪贴板");
        }

        return ok;
    }

    public void OpenWebConsole()
    {
        if (!string.IsNullOrWhiteSpace(Settings.ServerUrl))
        {
            OpenUrl(Settings.ServerUrl);
        }
    }

    public void OpenMessageInBrowser(string messageId)
    {
        if (!string.IsNullOrWhiteSpace(Settings.ServerUrl) && !string.IsNullOrWhiteSpace(messageId))
        {
            OpenUrl(_api.BuildMessageWebUrl(messageId));
        }
    }

    private async Task RegisterThisDeviceAsync()
    {
        try
        {
            await _api.RegisterDeviceAsync(
                installationId: Settings.InstallationId,
                name: $"{Environment.MachineName} (Windows)",
                platform: "windows",
                userAgent: $"PulseWindows/{UpdateService.CurrentVersion} ({Environment.OSVersion})");
            _lastDeviceRegisteredUtc = DateTimeOffset.UtcNow;
        }
        catch
        {
            // Non-fatal: WS delivery does not depend on device registration.
        }
    }

    private void OnRealtimeStateChanged(ConnectionState state, string? detail)
    {
        if (state == ConnectionState.AuthFailed)
        {
            LastError = detail ?? "登录已失效，请重新登录";
        }
        else if (state == ConnectionState.Connected)
        {
            LastError = null;
            if (DateTimeOffset.UtcNow - _lastDeviceRegisteredUtc > TimeSpan.FromMinutes(10))
            {
                _ = RegisterThisDeviceAsync();
            }
        }

        NotifyStateUpdated();
    }

    private void OnWsEventReceived(WsFrame.Event ev)
    {
        switch (ev.Type)
        {
            case "message.created" when ev.Message is not null:
                _ = HandleIncomingMessageAsync(ev.Message);
                break;

            case "message.updated":
                if (ev.Message is not null)
                {
                    UpsertMessageInUi(ev.Message);
                    if (!string.Equals(ev.Message.Status, "unread", StringComparison.OrdinalIgnoreCase))
                    {
                        _toastService.RemoveToastForMessage(ev.Message.Id);
                    }
                }
                else if (!string.IsNullOrEmpty(ev.AggregateId) &&
                         !string.Equals(ev.RawStatus, "unread", StringComparison.OrdinalIgnoreCase))
                {
                    _toastService.RemoveToastForMessage(ev.AggregateId);
                    _ = RefreshMessagesAsync(seedDeduperOnly: true);
                }
                break;

            case "message.deleted":
                if (!string.IsNullOrEmpty(ev.AggregateId))
                {
                    _toastService.RemoveToastForMessage(ev.AggregateId);
                    RemoveMessageInUi(ev.AggregateId);
                }
                break;
        }
    }

    private async Task HandleIncomingMessageAsync(PulseMessage message)
    {
        UpsertMessageInUi(message);

        if (!_deduper.TryMarkSeen(message.Id))
        {
            return;
        }

        var decision = MessageFilter.Evaluate(message, Settings, DateTimeOffset.UtcNow);
        if (!string.IsNullOrEmpty(decision.ExtractedOtp))
        {
            LatestOtp = decision.ExtractedOtp;
            LatestOtpMessageId = message.Id;
        }

        var autoCopied = false;
        if (decision.ShouldAutoCopyOtp && !string.IsNullOrEmpty(decision.ExtractedOtp))
        {
            autoCopied = await ClipboardHelper.TrySetTextAsync(decision.ExtractedOtp);
        }

        if (decision.ShouldToast)
        {
            _toastService.ShowMessageToast(message, decision.ExtractedOtp, autoCopied);
        }

        NotifyStateUpdated();
    }

    private async void OnToastCopyOtpClicked(string messageId, string otp)
    {
        await ClipboardHelper.TrySetTextAsync(otp);
        if (!string.IsNullOrEmpty(messageId))
        {
            await MarkReadAsync(messageId);
        }
    }

    private void UpsertMessageInUi(PulseMessage message)
    {
        var item = MessageViewItem.From(message, Settings.CustomExtractPatterns);
        RunOnUi(() =>
        {
            var existingIndex = -1;
            for (var i = 0; i < Messages.Count; i++)
            {
                if (Messages[i].Id == item.Id)
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                Messages[existingIndex] = item;
            }
            else
            {
                Messages.Insert(0, item);
                while (Messages.Count > MaxCachedMessages)
                {
                    Messages.RemoveAt(Messages.Count - 1);
                }
            }
        });
    }

    private void RemoveMessageInUi(string messageId)
    {
        RunOnUi(() =>
        {
            for (var i = Messages.Count - 1; i >= 0; i--)
            {
                if (Messages[i].Id == messageId)
                {
                    Messages.RemoveAt(i);
                }
            }
        });
    }

    private void HookSystemEvents()
    {
        if (_systemEventsHooked) return;
        _systemEventsHooked = true;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && IsLoggedIn)
        {
            _realtime.ForceReconnect();
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable && IsLoggedIn)
        {
            _realtime.ForceReconnect();
        }
    }

    private void NotifyStateUpdated()
    {
        RunOnUi(() => StateUpdated?.Invoke());
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = WpfApplication.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.InvokeAsync(action);
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failure.
        }
    }

    private static string? ParseQueryParam(string query, string key)
    {
        var trimmed = query.TrimStart('?');
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            var k = Uri.UnescapeDataString(pair[..idx]);
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[(idx + 1)..]);
            }
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_systemEventsHooked)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            _systemEventsHooked = false;
        }

        await _realtime.DisposeAsync();
        _api.Dispose();
    }
}
