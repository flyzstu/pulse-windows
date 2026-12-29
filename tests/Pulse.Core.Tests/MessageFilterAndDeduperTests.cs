using Pulse.Core.Models;
using Pulse.Core.Sync;
using Xunit;

namespace Pulse.Core.Tests;

public sealed class MessageFilterAndDeduperTests
{
    [Fact]
    public void Evaluate_FreshImessageOtp_ToastsAndAutoCopies()
    {
        var now = DateTimeOffset.Parse("2026-12-27T10:15:00Z");
        var msg = new PulseMessage(
            Id: "m1",
            Title: "106831321051384",
            Body: "【测试】您的验证码为：601910",
            Channel: "imessage",
            Priority: "high",
            Status: "unread",
            CreatedAt: "2026-12-27T10:14:40Z");

        var settings = new AppSettings
        {
            EnabledChannels = new List<string> { "imessage" },
            MinPriority = "normal",
            AutoCopyOtp = true,
            AutoCopyChannels = new List<string> { "imessage" },
            AutoCopyMaxAgeSeconds = 60,
        };

        var decision = MessageFilter.Evaluate(msg, settings, now);
        Assert.True(decision.ShouldToast);
        Assert.Equal("601910", decision.ExtractedOtp);
        Assert.True(decision.ShouldAutoCopyOtp);
    }

    [Fact]
    public void Evaluate_StaleOtpAfterSleep_ToastsWithoutOverwritingClipboard()
    {
        var now = DateTimeOffset.Parse("2026-12-27T10:20:00Z");
        var msg = new PulseMessage(
            Id: "m2",
            Title: "106831321051384",
            Body: "【测试】您的验证码为：601910",
            Channel: "imessage",
            Priority: "high",
            Status: "unread",
            CreatedAt: "2026-12-27T10:14:00Z");

        var settings = new AppSettings
        {
            AutoCopyOtp = true,
            AutoCopyMaxAgeSeconds = 60,
        };

        var decision = MessageFilter.Evaluate(msg, settings, now);
        Assert.True(decision.ShouldToast);
        Assert.Equal("601910", decision.ExtractedOtp);
        Assert.False(decision.ShouldAutoCopyOtp);
    }

    [Fact]
    public void Evaluate_FilteredOutChannelOrLowPriority_SkipsToastAndCopy()
    {
        var now = DateTimeOffset.UtcNow;
        var msg = new PulseMessage(
            Id: "m3",
            Title: "Alert",
            Body: "验证码 123456",
            Channel: "k8s",
            Priority: "low",
            Status: "unread",
            CreatedAt: now.ToString("O"));

        var settings = new AppSettings
        {
            EnabledChannels = new List<string> { "imessage", "t3tasks" },
            MinPriority = "normal",
            AutoCopyOtp = true,
        };

        var decision = MessageFilter.Evaluate(msg, settings, now);
        Assert.False(decision.ShouldToast);
        Assert.False(decision.ShouldAutoCopyOtp);
    }

    [Fact]
    public void Evaluate_OnlyOtpNotifications_SuppressesNonOtpAndAllowsOtp()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = new AppSettings
        {
            OnlyOtpNotifications = true,
            AutoCopyOtp = true,
        };

        var plainMsg = new PulseMessage(
            Id: "m-plain",
            Title: "10687223131600130",
            Body: "【淘宝闪购】你的订单超时权益已赔付2元可叠加红包",
            Channel: "imessage",
            Priority: "high",
            Status: "unread",
            CreatedAt: now.ToString("O"));

        var plainDecision = MessageFilter.Evaluate(plainMsg, settings, now);
        Assert.False(plainDecision.ShouldToast);
        Assert.Null(plainDecision.ExtractedOtp);
        Assert.False(plainDecision.ShouldAutoCopyOtp);

        var otpMsg = new PulseMessage(
            Id: "m-otp",
            Title: "106831321051384",
            Body: "【测试】您的验证码为：601910",
            Channel: "imessage",
            Priority: "high",
            Status: "unread",
            CreatedAt: now.ToString("O"));

        var otpDecision = MessageFilter.Evaluate(otpMsg, settings, now);
        Assert.True(otpDecision.ShouldToast);
        Assert.Equal("601910", otpDecision.ExtractedOtp);
        Assert.True(otpDecision.ShouldAutoCopyOtp);
    }

    [Fact]
    public void Evaluate_CustomChineseRegexWithOnlyOtpNotifications_ToastsAndAutoCopies()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = new AppSettings
        {
            OnlyOtpNotifications = true,
            AutoCopyOtp = true,
            CustomExtractPatterns = new List<string> { @"取件码[：:\s]*([0-9A-Za-z-]+)" },
        };

        var pickupMsg = new PulseMessage(
            Id: "m-pickup",
            Title: "106550450012648",
            Body: "【欢猫驿站】请凭取件码396947到智能柜取件",
            Channel: "imessage",
            Priority: "high",
            Status: "unread",
            CreatedAt: now.ToString("O"));

        var decision = MessageFilter.Evaluate(pickupMsg, settings, now);
        Assert.True(decision.ShouldToast);
        Assert.Equal("396947", decision.ExtractedOtp);
        Assert.True(decision.ShouldAutoCopyOtp);
    }

    [Fact]
    public void Evaluate_TagFiltersAndAutoCopyTags_WorkAsExpected()
    {
        var now = DateTimeOffset.UtcNow;
        var msg = new PulseMessage(
            Id: "m-tags",
            Title: "招商银行",
            Body: "您的验证码为 482910",
            Channel: "personal",
            Priority: "normal",
            Status: "unread",
            Tags: new[] { "sms", "sim1", "otp" },
            CreatedAt: now.ToString("O"));

        var mutedSettings = new AppSettings { MutedTags = new List<string> { "#sms" } };
        var mutedDecision = MessageFilter.Evaluate(msg, mutedSettings, now);
        Assert.False(mutedDecision.ShouldToast);

        var allowSettings = new AppSettings
        {
            EnabledTags = new List<string> { "sms" },
            AutoCopyTags = new List<string> { "bank" },
            AutoCopyOtp = true,
        };
        var allowDecision = MessageFilter.Evaluate(msg, allowSettings, now);
        Assert.True(allowDecision.ShouldToast);
        Assert.Equal("482910", allowDecision.ExtractedOtp);
        Assert.False(allowDecision.ShouldAutoCopyOtp);

        allowSettings.AutoCopyTags = new List<string> { "#otp" };
        var copyDecision = MessageFilter.Evaluate(msg, allowSettings, now);
        Assert.True(copyDecision.ShouldAutoCopyOtp);
    }

    [Fact]
    public void Deduper_EvictsOldestBeyondCapacity()
    {
        var deduper = new NotificationDeduper(capacity: 16);
        for (var i = 0; i < 16; i++)
        {
            Assert.True(deduper.TryMarkSeen($"id-{i}"));
        }

        Assert.False(deduper.TryMarkSeen("id-0"));
        Assert.True(deduper.TryMarkSeen("id-16"));
        // id-0 was evicted
        Assert.True(deduper.TryMarkSeen("id-0"));
    }
}
