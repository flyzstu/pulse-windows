using Pulse.Core.Models;
using Pulse.Core.Otp;

namespace Pulse.Core.Sync;

public sealed record NotificationDecision(
    bool ShouldToast,
    string? ExtractedOtp,
    bool ShouldAutoCopyOtp);

public static class MessageFilter
{
    public static int PriorityRank(string? priority) => priority?.ToLowerInvariant() switch
    {
        "low" => 0,
        "normal" => 1,
        "high" => 2,
        "critical" => 3,
        _ => 1,
    };

    public static NotificationDecision Evaluate(
        PulseMessage message,
        AppSettings settings,
        DateTimeOffset nowUtc)
    {
        if (string.Equals(message.Status, "read", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(message.Status, "archived", StringComparison.OrdinalIgnoreCase))
        {
            return new NotificationDecision(false, null, false);
        }

        var otp = OtpExtractor.Extract(message.Title, message.Body, settings.CustomExtractPatterns);

        if (settings.AreNotificationsPaused(nowUtc))
        {
            return new NotificationDecision(false, otp, false);
        }

        var channelAllowed = settings.EnabledChannels.Count == 0 ||
                             settings.EnabledChannels.Any(c =>
                                 string.Equals(c, message.Channel, StringComparison.OrdinalIgnoreCase));

        if (!channelAllowed)
        {
            return new NotificationDecision(false, otp, false);
        }

        var messageTags = message.Tags ?? Array.Empty<string>();
        if (settings.MutedTags.Count > 0 &&
            messageTags.Any(mt => settings.MutedTags.Any(muted =>
                string.Equals(mt, muted.TrimStart('#'), StringComparison.OrdinalIgnoreCase))))
        {
            return new NotificationDecision(false, otp, false);
        }

        if (settings.EnabledTags.Count > 0 &&
            !messageTags.Any(mt => settings.EnabledTags.Any(enabled =>
                string.Equals(mt, enabled.TrimStart('#'), StringComparison.OrdinalIgnoreCase))))
        {
            return new NotificationDecision(false, otp, false);
        }

        if (PriorityRank(message.Priority) < PriorityRank(settings.MinPriority))
        {
            return new NotificationDecision(false, otp, false);
        }

        if (settings.OnlyOtpNotifications && string.IsNullOrEmpty(otp))
        {
            return new NotificationDecision(false, null, false);
        }

        var shouldAutoCopy = false;
        if (otp is not null && settings.AutoCopyOtp)
        {
            var autoCopyChannelAllowed = settings.AutoCopyChannels.Count == 0 ||
                                         settings.AutoCopyChannels.Any(c =>
                                             string.Equals(c, message.Channel, StringComparison.OrdinalIgnoreCase));

            var autoCopyTagAllowed = settings.AutoCopyTags.Count == 0 ||
                                     messageTags.Any(mt => settings.AutoCopyTags.Any(allowed =>
                                         string.Equals(mt, allowed.TrimStart('#'), StringComparison.OrdinalIgnoreCase)));

            var isFresh = true;
            if (settings.AutoCopyMaxAgeSeconds > 0 && message.CreatedAtUtc is { } createdUtc)
            {
                var age = nowUtc - createdUtc;
                isFresh = age <= TimeSpan.FromSeconds(settings.AutoCopyMaxAgeSeconds);
            }

            shouldAutoCopy = autoCopyChannelAllowed && autoCopyTagAllowed && isFresh;
        }

        return new NotificationDecision(true, otp, shouldAutoCopy);
    }
}
