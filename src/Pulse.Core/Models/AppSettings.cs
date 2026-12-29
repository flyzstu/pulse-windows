using System.Text.Json.Serialization;

namespace Pulse.Core.Models;

public sealed class AppSettings
{
    public string ServerUrl { get; set; } = "";

    public string InstallationId { get; set; } = "";

    public long LastSequence { get; set; } = 0;

    /// <summary>
    /// Empty list means all channels are enabled for desktop notifications.
    /// Non-empty list restricts notifications to the specified channel slugs.
    /// </summary>
    public List<string> EnabledChannels { get; set; } = new();

    /// <summary>
    /// Optional tag allowlist for desktop notifications. Empty means all tags allowed.
    /// </summary>
    public List<string> EnabledTags { get; set; } = new();

    /// <summary>
    /// Messages carrying any tag in this list will not pop a desktop Toast.
    /// </summary>
    public List<string> MutedTags { get; set; } = new();

    /// <summary>
    /// Optional tag allowlist for automatic OTP clipboard copy. Empty means all tags allowed.
    /// </summary>
    public List<string> AutoCopyTags { get; set; } = new();

    /// <summary>
    /// Minimum message priority to pop a Toast notification: low | normal | high | critical.
    /// </summary>
    public string MinPriority { get; set; } = "low";

    /// <summary>
    /// Automatically extract 4-8 digit OTP codes and copy them to the Windows clipboard.
    /// </summary>
    public bool AutoCopyOtp { get; set; } = true;

    /// <summary>
    /// When true, only messages containing an extracted verification code pop a desktop Toast.
    /// Non-OTP messages still appear silently in the tray history flyout.
    /// </summary>
    public bool OnlyOtpNotifications { get; set; } = false;

    /// <summary>
    /// Empty list means auto-copy applies to all notification-eligible channels.
    /// Non-empty list restricts auto-copy to specific channel slugs (e.g. ["imessage"]).
    /// </summary>
    public List<string> AutoCopyChannels { get; set; } = new();

    /// <summary>
    /// Custom regex patterns (one per entry, Unicode/Chinese supported) evaluated before the built-in OTP rules.
    /// Extracts named group (?&lt;code&gt;...), else group 1, else full match.
    /// </summary>
    public List<string> CustomExtractPatterns { get; set; } = new();

    /// <summary>
    /// Only auto-copy OTP if message age is within this threshold (seconds).
    /// Prevents catch-up/replay messages after sleep from overwriting the clipboard.
    /// </summary>
    public int AutoCopyMaxAgeSeconds { get; set; } = 60;

    /// <summary>
    /// Launch automatically when Windows starts (HKCU Run).
    /// </summary>
    public bool LaunchAtStartup { get; set; } = false;

    /// <summary>
    /// Global hotkey enabled for re-copying the latest OTP (Ctrl+Alt+V).
    /// </summary>
    public bool EnableGlobalHotkey { get; set; } = true;

    /// <summary>
    /// Optional timestamp until which Toast popups are paused.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? NotificationsPausedUntil { get; set; }

    public bool AreNotificationsPaused(DateTimeOffset now) =>
        NotificationsPausedUntil.HasValue && NotificationsPausedUntil.Value > now;
}
