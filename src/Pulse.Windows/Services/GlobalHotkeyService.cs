using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Pulse.Windows.Services;

/// <summary>
/// Registers a lightweight global Win32 hotkey (Ctrl+Alt+V) to re-copy the latest OTP code anytime.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x5055; // "PU"
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkV = 0x56;

    private HwndSource? _source;
    private bool _registered;

    public event Action? HotkeyPressed;

    public void SetEnabled(bool enabled)
    {
        if (enabled && !_registered)
        {
            Register();
        }
        else if (!enabled && _registered)
        {
            Unregister();
        }
    }

    private void Register()
    {
        if (_source is null)
        {
            var parameters = new HwndSourceParameters("PulseWindowsHotkeySink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
            };
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);
        }

        _registered = RegisterHotKey(_source.Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkV);
    }

    private void Unregister()
    {
        if (_registered && _source is not null)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
