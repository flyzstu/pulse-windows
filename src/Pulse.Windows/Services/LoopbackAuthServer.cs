using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Pulse.Windows.Services;

/// <summary>
/// RFC 8252 ephemeral loopback HTTP listener on 127.0.0.1:<random_port>/callback.
/// Uses TcpListener directly so no Windows HTTP.SYS URLACL reservation or admin privileges are required.
/// </summary>
public sealed class LoopbackAuthServer : IDisposable
{
    private readonly TcpListener _listener;
    private bool _disposed;

    public int Port { get; }
    public string CallbackUri => $"http://127.0.0.1:{Port}/callback";

    public LoopbackAuthServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public async Task<string> WaitForCodeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

            var requestLine = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(requestLine))
            {
                continue;
            }

            // Drain headers so the browser receives a clean HTTP response without connection reset.
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(ct)))
            {
                // skip
            }

            var parts = requestLine.Split(' ');
            var target = parts.Length >= 2 ? parts[1] : "/";

            if (!target.StartsWith("/callback", StringComparison.OrdinalIgnoreCase))
            {
                await WriteHttpResponseAsync(stream, "204 No Content", "text/plain; charset=utf-8", "", ct);
                continue;
            }

            var queryIdx = target.IndexOf('?');
            var query = queryIdx >= 0 ? target[(queryIdx + 1)..] : "";
            var code = ParseQueryParam(query, "code");

            if (string.IsNullOrWhiteSpace(code))
            {
                const string errHtml = """
                <!doctype html>
                <html lang="zh-CN"><head><meta charset="utf-8"><title>Pulse 登录失败</title></head>
                <body style="font-family:system-ui,-apple-system,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;background:#f8fafc;color:#0f172a;">
                  <div style="text-align:center;background:#fff;padding:28px 36px;border-radius:12px;box-shadow:0 6px 24px rgba(15,23,42,.08);">
                    <h2 style="margin:0 0 8px;color:#dc2626;">登录回调缺少授权码</h2>
                    <p style="margin:0;color:#475569;">请返回 Pulse Windows 重新发起登录。</p>
                  </div>
                </body></html>
                """;
                await WriteHttpResponseAsync(stream, "400 Bad Request", "text/html; charset=utf-8", errHtml, ct);
                throw new InvalidOperationException("登录回调缺少 code 参数");
            }

            const string okHtml = """
            <!doctype html>
            <html lang="zh-CN"><head><meta charset="utf-8"><title>Pulse 登录成功</title></head>
            <body style="font-family:system-ui,-apple-system,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;background:#f8fafc;color:#0f172a;">
              <div style="text-align:center;background:#fff;padding:28px 36px;border-radius:12px;box-shadow:0 6px 24px rgba(15,23,42,.08);">
                <h2 style="margin:0 0 8px;color:#16a34a;">Pulse Windows 登录成功</h2>
                <p style="margin:0;color:#475569;">您可以关闭此标签页并返回桌面托盘应用。</p>
              </div>
              <script>setTimeout(function(){ window.close(); }, 1500);</script>
            </body></html>
            """;
            await WriteHttpResponseAsync(stream, "200 OK", "text/html; charset=utf-8", okHtml, ct);
            return code;
        }

        throw new OperationCanceledException(ct);
    }

    private static async Task WriteHttpResponseAsync(
        NetworkStream stream,
        string status,
        string contentType,
        string body,
        CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = $"HTTP/1.1 {status}\r\n" +
                     $"Content-Type: {contentType}\r\n" +
                     $"Content-Length: {bodyBytes.Length}\r\n" +
                     "Cache-Control: no-store\r\n" +
                     "Connection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, ct);
        }
        await stream.FlushAsync(ct);
    }

    private static string? ParseQueryParam(string query, string key)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            var k = Uri.UnescapeDataString(pair[..idx]);
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[(idx + 1)..]);
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _listener.Stop(); } catch { /* ignore */ }
    }
}
