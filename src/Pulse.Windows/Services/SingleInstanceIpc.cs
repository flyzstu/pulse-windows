using System.IO;
using System.IO.Pipes;
using System.Text;

namespace Pulse.Windows.Services;

/// <summary>
/// Ensures only one instance of PulseWindows runs per user session,
/// and forwards `pulse://auth/callback?code=...` arguments from secondary launches to the primary instance.
/// </summary>
public sealed class SingleInstanceIpc : IDisposable
{
    private const string MutexName = @"Local\PulseWindowsSingleInstanceMutex";
    private const string PipeName = "PulseWindowsIpcPipe_v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public bool IsPrimaryInstance { get; private set; }
    public event Action<string>? MessageReceived;

    public bool TryAcquirePrimary()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
        if (createdNew)
        {
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => ListenLoopAsync(_cts.Token));
        }

        return createdNew;
    }

    public static void ForwardToPrimary(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
            // Primary instance may be exiting.
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var payload = await reader.ReadToEndAsync(ct);
                if (!string.IsNullOrWhiteSpace(payload))
                {
                    MessageReceived?.Invoke(payload.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct);
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (IsPrimaryInstance && _mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
        _mutex?.Dispose();
    }
}
