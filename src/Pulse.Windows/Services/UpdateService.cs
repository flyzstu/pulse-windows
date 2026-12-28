using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using Pulse.Core.Updates;

namespace Pulse.Windows.Services;

/// <summary>
/// Checks GitHub Releases for newer Pulse Windows versions, downloads the matching MSI installer,
/// verifies SHA256 against SHA256SUMS.txt, and launches msiexec for seamless MajorUpgrade + auto-relaunch.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private readonly HttpClient _http;
    private readonly Action _requestAppExitForUpdate;

    public UpdateCheckResult? LatestResult { get; private set; }
    public bool IsBusy { get; private set; }

    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? "0.1.8" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public static bool IsStandaloneBuild
    {
        get
        {
#if PULSE_STANDALONE
            return true;
#else
            return false;
#endif
        }
    }

    public event Action<UpdateCheckResult>? UpdateFound;

    public UpdateService(Action requestAppExitForUpdate)
    {
        _requestAppExitForUpdate = requestAppExitForUpdate;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var result = await UpdateChecker.CheckLatestAsync(_http, CurrentVersion, IsStandaloneBuild, ct: ct);
        LatestResult = result;
        if (result.HasUpdate)
        {
            UpdateFound?.Invoke(result);
        }

        return result;
    }

    public async Task<string?> DownloadAndInstallAsync(
        UpdateCheckResult update,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return "更新任务正在进行中";
        }

        if (string.IsNullOrWhiteSpace(update.MsiDownloadUrl) || string.IsNullOrWhiteSpace(update.MsiFileName))
        {
            // Fallback to opening release page in browser if release has no MSI asset.
            OpenUrl(update.ReleaseUrl);
            return "该版本未附带 MSI 安装包，已打开下载页面";
        }

        IsBusy = true;
        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "PulseWindowsUpdate");
            Directory.CreateDirectory(tempDir);
            var msiPath = Path.Combine(tempDir, update.MsiFileName);

            onProgress?.Invoke($"正在下载 {update.LatestVersion} ({update.MsiFileName})...");
            using (var req = new HttpRequestMessage(HttpMethod.Get, update.MsiDownloadUrl))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", $"PulseWindows/{CurrentVersion}");
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();

                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(msiPath);
                await input.CopyToAsync(output, ct);
            }

            if (!string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl))
            {
                onProgress?.Invoke("正在校验安装包 SHA256...");
                using var sumReq = new HttpRequestMessage(HttpMethod.Get, update.ChecksumsDownloadUrl);
                sumReq.Headers.TryAddWithoutValidation("User-Agent", $"PulseWindows/{CurrentVersion}");
                using var sumResp = await _http.SendAsync(sumReq, ct);
                if (sumResp.IsSuccessStatusCode)
                {
                    var sumsText = await sumResp.Content.ReadAsStringAsync(ct);
                    var expected = UpdateChecker.ParseExpectedSha256(sumsText, update.MsiFileName);
                    if (!string.IsNullOrEmpty(expected))
                    {
                        var actual = await UpdateChecker.ComputeFileSha256Async(msiPath, ct);
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(msiPath); } catch { /* ignore */ }
                            return "安装包 SHA256 校验失败，已中止更新";
                        }
                    }
                }
            }

            onProgress?.Invoke("校验通过，正在启动 MSI 覆盖升级...");
            LaunchMsiUpgradeAndRelaunch(msiPath);
            _requestAppExitForUpdate();
            return null;
        }
        catch (Exception ex)
        {
            return $"更新失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static void LaunchMsiUpgradeAndRelaunch(string msiPath)
    {
        // Use a tiny cmd wrapper so msiexec runs after this process exits, then relaunches the installed exe.
        var installedExe = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "PulseWindows",
            "PulseWindows.exe");

        var scriptPath = Path.Combine(Path.GetTempPath(), "PulseWindowsUpdate", "run-upgrade.cmd");
        var script =
            "@echo off\r\n" +
            "timeout /t 1 /nobreak >nul\r\n" +
            $"msiexec /i \"{msiPath}\" /passive /norestart\r\n" +
            $"if exist \"{installedExe}\" start \"\" \"{installedExe}\"\r\n";

        File.WriteAllText(scriptPath, script);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open error.
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
