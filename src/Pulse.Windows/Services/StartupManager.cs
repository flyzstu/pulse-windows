using Microsoft.Win32;

namespace Pulse.Windows.Services;

/// <summary>
/// Manages per-user (HKCU, no UAC needed) Windows auto-start and custom `pulse://` URL protocol registration
/// for OIDC browser login handoff (`pulse://auth/callback?code=...`).
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "PulseWindows";
    private const string ProtocolKeyPath = @"Software\Classes\pulse";

    public static void SetLaunchAtStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null) return;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    key.SetValue(RunValueName, $"\"{exe}\"");
                }
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry errors in restricted environments.
        }
    }

    public static bool IsLaunchAtStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void RegisterCustomUrlScheme()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;

            using var root = Registry.CurrentUser.CreateSubKey(ProtocolKeyPath);
            if (root is null) return;
            root.SetValue("", "URL:Pulse Auth Protocol");
            root.SetValue("URL Protocol", "");

            using var cmd = root.CreateSubKey(@"shell\open\command");
            cmd?.SetValue("", $"\"{exe}\" \"%1\"");
        }
        catch
        {
            // Ignore registry errors.
        }
    }
}
