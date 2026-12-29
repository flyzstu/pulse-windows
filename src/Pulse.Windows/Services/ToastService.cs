using Microsoft.Toolkit.Uwp.Notifications;
using Pulse.Core.Models;

namespace Pulse.Windows.Services;

public sealed class ToastService : IDisposable
{
    private const string ToastGroup = "pulse-messages";

    public event Action<string, string>? CopyOtpClicked;
    public event Action<string>? MarkReadClicked;
    public event Action<string>? OpenMessageClicked;

    public ToastService()
    {
        ToastNotificationManagerCompat.OnActivated += OnToastActivated;
    }

    public void ShowMessageToast(PulseMessage message, string? extractedOtp, bool autoCopied)
    {
        try
        {
            var channelLabel = string.IsNullOrWhiteSpace(message.Channel) ? "pulse" : message.Channel;
            var tagSuffix = message.Tags is { Count: > 0 }
                ? " · " + string.Join(" ", message.Tags.Take(2).Select(t => $"#{t}"))
                : "";
            var scopeLabel = channelLabel + tagSuffix;
            var header = autoCopied && !string.IsNullOrEmpty(extractedOtp)
                ? $"[{scopeLabel}] 已自动复制验证码 {extractedOtp}"
                : $"[{scopeLabel}] {message.Title}";

            var body = string.IsNullOrWhiteSpace(message.Body) ? message.Title : message.Body.Trim();
            if (body.Length > 260)
            {
                body = body[..260] + "…";
            }

            var builder = new ToastContentBuilder()
                .AddArgument("action", "open")
                .AddArgument("messageId", message.Id)
                .AddText(header)
                .AddText(body);

            if (!string.IsNullOrEmpty(extractedOtp))
            {
                builder.AddButton(new ToastButton()
                    .SetContent($"复制 {extractedOtp}")
                    .AddArgument("action", "copy_otp")
                    .AddArgument("messageId", message.Id)
                    .AddArgument("otp", extractedOtp)
                    .SetBackgroundActivation());
            }

            builder.AddButton(new ToastButton()
                .SetContent("标为已读")
                .AddArgument("action", "mark_read")
                .AddArgument("messageId", message.Id)
                .SetBackgroundActivation());

            if (string.Equals(message.Priority, "low", StringComparison.OrdinalIgnoreCase))
            {
                builder.AddAudio(new ToastAudio { Silent = true });
            }
            else if (string.Equals(message.Priority, "critical", StringComparison.OrdinalIgnoreCase))
            {
                builder.SetToastScenario(ToastScenario.Alarm);
            }

            builder.Show(toast =>
            {
                toast.Tag = MakeToastTag(message.Id);
                toast.Group = ToastGroup;
            });
        }
        catch
        {
            // Ignore Toast delivery errors on unsupported OS/environments.
        }
    }

    public void ShowSimpleToast(string title, string body)
    {
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(body)
                .Show();
        }
        catch
        {
            // Ignore Toast errors.
        }
    }

    public void RemoveToastForMessage(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return;
        try
        {
            ToastNotificationManagerCompat.History.Remove(MakeToastTag(messageId), ToastGroup);
        }
        catch
        {
            // Ignore if already dismissed.
        }
    }

    private void OnToastActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        var args = ToastArguments.Parse(e.Argument);
        args.TryGetValue("action", out var action);
        args.TryGetValue("messageId", out var messageId);

        switch (action)
        {
            case "copy_otp":
                if (args.TryGetValue("otp", out var otp) && !string.IsNullOrEmpty(otp))
                {
                    CopyOtpClicked?.Invoke(messageId ?? "", otp);
                }
                break;

            case "mark_read":
                if (!string.IsNullOrEmpty(messageId))
                {
                    MarkReadClicked?.Invoke(messageId);
                }
                break;

            default:
                if (!string.IsNullOrEmpty(messageId))
                {
                    OpenMessageClicked?.Invoke(messageId);
                }
                break;
        }
    }

    private static string MakeToastTag(string messageId)
    {
        // WinRT Toast Tag max length is 64 characters.
        var clean = messageId.Replace("-", "", StringComparison.Ordinal);
        return clean.Length <= 64 ? clean : clean[..64];
    }

    public void Dispose()
    {
        ToastNotificationManagerCompat.OnActivated -= OnToastActivated;
    }
}
