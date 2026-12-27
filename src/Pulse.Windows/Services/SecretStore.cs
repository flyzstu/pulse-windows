using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Pulse.Windows.Services;

/// <summary>
/// Encrypts and persists the Pulse session token using Windows DPAPI (CurrentUser scope).
/// Never stores plaintext credentials on disk.
/// </summary>
public sealed class SecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("pulse-windows-dpapi-v1");
    private readonly string _secretPath;

    public SecretStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _secretPath = Path.Combine(dataDirectory, "session.dpapi");
    }

    public string? LoadSessionToken()
    {
        if (!File.Exists(_secretPath))
        {
            return null;
        }

        try
        {
            var encrypted = File.ReadAllBytes(_secretPath);
            var raw = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            var token = Encoding.UTF8.GetString(raw).Trim();
            return string.IsNullOrEmpty(token) ? null : token;
        }
        catch
        {
            return null;
        }
    }

    public void SaveSessionToken(string sessionToken)
    {
        var raw = Encoding.UTF8.GetBytes(sessionToken.Trim());
        var encrypted = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_secretPath, encrypted);
    }

    public void ClearSessionToken()
    {
        if (File.Exists(_secretPath))
        {
            File.Delete(_secretPath);
        }
    }
}
