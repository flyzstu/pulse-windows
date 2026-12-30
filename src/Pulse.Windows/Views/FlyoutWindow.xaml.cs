using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pulse.Core.Realtime;
using Pulse.Windows.Services;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;

namespace Pulse.Windows.Views;

public partial class FlyoutWindow : Window
{
    private readonly PulseRuntime _runtime;
    private readonly Action _openSettings;
    private bool _suppressDeactivate;

    public FlyoutWindow(PulseRuntime runtime, Action openSettings)
    {
        InitializeComponent();
        _runtime = runtime;
        _openSettings = openSettings;

        _runtime.StateUpdated += RefreshState;
        _runtime.Messages.CollectionChanged += OnMessagesChanged;
        _runtime.Channels.CollectionChanged += OnChannelsChanged;
        _runtime.Tags.CollectionChanged += OnTagsChanged;

        RebuildChannelFilter();
        RebuildTagFilter();
        RefreshState();
        ApplyFilter();
    }

    public void ShowNearTray()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 8;
        Top = workArea.Bottom - Height - 8;

        Show();
        Activate();
        _ = _runtime.RefreshMessagesAsync();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (!_suppressDeactivate && IsVisible)
        {
            Hide();
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ApplyFilter();

    private void OnChannelsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildChannelFilter();

    private void OnTagsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildTagFilter();

    private void RebuildChannelFilter()
    {
        var previous = ChannelFilterBox.SelectedItem as string ?? "全部频道";
        ChannelFilterBox.Items.Clear();
        ChannelFilterBox.Items.Add("全部频道");
        foreach (var ch in _runtime.Channels)
        {
            ChannelFilterBox.Items.Add(ch.Slug);
        }

        ChannelFilterBox.SelectedItem = ChannelFilterBox.Items.Contains(previous) ? previous : "全部频道";
    }

    private void RebuildTagFilter()
    {
        var previous = TagFilterBox.SelectedItem as string ?? "全部标签";
        TagFilterBox.Items.Clear();
        TagFilterBox.Items.Add("全部标签");
        foreach (var tag in _runtime.Tags)
        {
            TagFilterBox.Items.Add($"#{tag.Tag}");
        }

        TagFilterBox.SelectedItem = TagFilterBox.Items.Contains(previous) ? previous : "全部标签";
    }

    private void RefreshState()
    {
        var paused = _runtime.Settings.AreNotificationsPaused(DateTimeOffset.UtcNow);
        if (!_runtime.IsLoggedIn)
        {
            StatusDot.Fill = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
            StatusLabel.Text = "未登录";
        }
        else
        {
            var (color, text) = _runtime.ConnectionState switch
            {
                ConnectionState.Connected => (WpfColor.FromRgb(34, 197, 94), paused ? "已连接（已静音）" : "实时在线"),
                ConnectionState.Connecting => (WpfColor.FromRgb(245, 158, 11), "连接中..."),
                ConnectionState.Reconnecting => (WpfColor.FromRgb(245, 158, 11), "重连中..."),
                ConnectionState.AuthFailed => (WpfColor.FromRgb(239, 68, 68), "登录已失效"),
                _ => (WpfColor.FromRgb(148, 163, 184), "离线"),
            };
            StatusDot.Fill = new SolidColorBrush(color);
            StatusLabel.Text = text;
        }

        FooterHint.Text = !string.IsNullOrEmpty(_runtime.LatestOtp)
            ? $"最新验证码: {_runtime.LatestOtp} (Ctrl+Alt+V)"
            : "快捷键 Ctrl+Alt+V 复制最新验证码";
    }

    private void ApplyFilter()
    {
        var selectedChannel = ChannelFilterBox.SelectedItem as string;
        var selectedTag = TagFilterBox.SelectedItem as string;
        var normalizedSelectedTag = (!string.IsNullOrEmpty(selectedTag) && selectedTag != "全部标签")
            ? selectedTag.TrimStart('#')
            : null;
        var keyword = SearchBox.Text?.Trim() ?? "";

        var filtered = _runtime.Messages.Where(m =>
        {
            if (!string.IsNullOrEmpty(selectedChannel) && selectedChannel != "全部频道" &&
                !string.Equals(m.Channel, selectedChannel, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(normalizedSelectedTag) &&
                !m.Tags.Any(t => string.Equals(t, normalizedSelectedTag, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(keyword))
            {
                var normalizedTag = keyword.TrimStart('#');
                return m.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                       m.Body.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                       m.Tags.Any(t => t.Contains(normalizedTag, StringComparison.OrdinalIgnoreCase));
            }

            return true;
        }).ToList();

        MessagesList.ItemsSource = filtered;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void OnCopyOtpClick(object sender, RoutedEventArgs e)
    {
        if ((sender as WpfButton)?.Tag is MessageViewItem item && !string.IsNullOrEmpty(item.ExtractedOtp))
        {
            await ClipboardHelper.TrySetTextAsync(item.ExtractedOtp);
            FooterHint.Text = $"已复制验证码: {item.ExtractedOtp}";
            if (item.IsUnread)
            {
                await _runtime.MarkReadAsync(item.Id);
            }
        }
    }

    private async void OnCopyBodyClick(object sender, RoutedEventArgs e)
    {
        if ((sender as WpfButton)?.Tag is MessageViewItem item)
        {
            var text = string.IsNullOrWhiteSpace(item.Body) ? item.Title : item.Body;
            await ClipboardHelper.TrySetTextAsync(text);
            FooterHint.Text = "已复制消息正文";
        }
    }

    private async void OnMarkReadClick(object sender, RoutedEventArgs e)
    {
        if ((sender as WpfButton)?.Tag is MessageViewItem item)
        {
            await _runtime.MarkReadAsync(item.Id);
        }
    }

    private void OnOpenWebClick(object sender, RoutedEventArgs e)
    {
        if ((sender as WpfButton)?.Tag is MessageViewItem item)
        {
            _runtime.OpenMessageInBrowser(item.Id);
            Hide();
        }
    }

    private async void OnMarkAllReadClick(object sender, RoutedEventArgs e)
    {
        var selected = ChannelFilterBox.SelectedItem as string;
        var channel = selected is null or "全部频道" ? null : selected;
        await _runtime.MarkAllReadAsync(channel);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        _suppressDeactivate = true;
        Hide();
        _openSettings();
        _suppressDeactivate = false;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await _runtime.RefreshMessagesAsync();
    }
}
