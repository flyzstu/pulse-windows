using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace Pulse.Windows.Services;

/// <summary>
/// Thread-safe clipboard writer with retry for transient Windows clipboard locks (CLIPBRD_E_CANT_OPEN).
/// </summary>
public static class ClipboardHelper
{
    public static Task<bool> TrySetTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Task.FromResult(false);
        }

        var dispatcher = WpfApplication.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>();
        dispatcher.InvokeAsync(async () =>
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    WpfClipboard.SetText(text);
                    tcs.TrySetResult(true);
                    return;
                }
                catch
                {
                    await Task.Delay(40);
                }
            }

            tcs.TrySetResult(false);
        });

        return tcs.Task;
    }
}
