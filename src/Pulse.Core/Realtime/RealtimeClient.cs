using System.Net.WebSockets;
using System.Text;
using Pulse.Core.Api;

namespace Pulse.Core.Realtime;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    AuthFailed,
}

/// <summary>
/// Manages the resilient WebSocket lifecycle against Pulse (/api/v1/ws):
/// ticket exchange -> connect -> server.connected -> client.resume -> live events + heartbeat + backoff.
/// </summary>
public sealed class RealtimeClient : IAsyncDisposable
{
    private readonly PulseApiClient _api;
    private readonly Func<string> _baseUrlProvider;
    private readonly Func<long> _sequenceGetter;
    private readonly Action<long> _sequenceSetter;

    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _connCts;
    private Task? _loopTask;
    private int _backoffAttempt;

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    public event Action<ConnectionState, string?>? StateChanged;
    public event Action<WsFrame.Event>? EventReceived;
    public event Action<long>? ResyncRequested;

    public RealtimeClient(
        PulseApiClient api,
        Func<string> baseUrlProvider,
        Func<long> sequenceGetter,
        Action<long> sequenceSetter)
    {
        _api = api;
        _baseUrlProvider = baseUrlProvider;
        _sequenceGetter = sequenceGetter;
        _sequenceSetter = sequenceSetter;
    }

    public void Start()
    {
        if (_loopTask is not null && !_loopTask.IsCompleted)
        {
            return;
        }

        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_loopCts.Token));
    }

    public void ForceReconnect()
    {
        _backoffAttempt = 0;
        try
        {
            _connCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race.
        }
    }

    public async Task StopAsync()
    {
        if (_loopCts is not null)
        {
            _loopCts.Cancel();
        }

        if (_connCts is not null)
        {
            _connCts.Cancel();
        }

        if (_loopTask is not null)
        {
            try
            {
                await _loopTask;
            }
            catch
            {
                // Expected on shutdown.
            }
        }

        SetState(ConnectionState.Disconnected, null);
    }

    private void SetState(ConnectionState next, string? detail)
    {
        State = next;
        StateChanged?.Invoke(next, detail);
    }

    private async Task RunLoopAsync(CancellationToken outerCt)
    {
        while (!outerCt.IsCancellationRequested)
        {
            SetState(_backoffAttempt == 0 ? ConnectionState.Connecting : ConnectionState.Reconnecting, null);

            try
            {
                using var connCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
                _connCts = connCts;
                await RunSingleConnectionAsync(connCts.Token);
            }
            catch (PulseHttpException ex) when (ex.Status == 401 || ex.Code == "unauthorized")
            {
                SetState(ConnectionState.AuthFailed, ex.UserMessage);
                return;
            }
            catch (OperationCanceledException) when (outerCt.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // ForceReconnect triggered; immediately reconnect.
                continue;
            }
            catch (Exception ex)
            {
                SetState(ConnectionState.Reconnecting, ex.Message);
            }
            finally
            {
                _connCts = null;
            }

            if (outerCt.IsCancellationRequested)
            {
                break;
            }

            var delay = ComputeBackoffDelay(_backoffAttempt++);
            try
            {
                await Task.Delay(delay, outerCt);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunSingleConnectionAsync(CancellationToken ct)
    {
        var ticket = await _api.RequestWsTicketAsync(ct);
        var baseUrl = _baseUrlProvider();
        var wsUri = WsProtocol.BuildWsUri(baseUrl, ticket.Ticket)
                    ?? throw new PulseProtocolException("无法构造 WebSocket 地址");

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", PulseApiClient.OriginOf(baseUrl));
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        await ws.ConnectAsync(wsUri, ct);

        _backoffAttempt = 0;
        SetState(ConnectionState.Connected, null);

        var heartbeatSeconds = 25;
        var lastPongUtc = DateTimeOffset.UtcNow;
        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        Task? heartbeatTask = null;
        var buffer = new byte[16 * 1024];

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var text = await ReceiveTextMessageAsync(ws, buffer, ct);
                if (text is null)
                {
                    break;
                }

                var frame = WsProtocol.Parse(text);
                if (frame is null)
                {
                    continue;
                }

                switch (frame)
                {
                    case WsFrame.Connected connected:
                        heartbeatSeconds = Math.Clamp(connected.HeartbeatSeconds, 10, 120);
                        lastPongUtc = DateTimeOffset.UtcNow;

                        var currentSeq = _sequenceGetter();
                        if (currentSeq <= 0 && connected.LatestSequence > 0)
                        {
                            // First-time connection: anchor at current high watermark so we don't flood old history.
                            _sequenceSetter(connected.LatestSequence);
                            currentSeq = connected.LatestSequence;
                        }

                        await SendTextAsync(ws, WsProtocol.BuildClientResumeFrame(currentSeq), ct);

                        heartbeatTask ??= Task.Run(async () =>
                        {
                            while (!heartbeatCts.IsCancellationRequested && ws.State == WebSocketState.Open)
                            {
                                await Task.Delay(TimeSpan.FromSeconds(heartbeatSeconds), heartbeatCts.Token);
                                if (DateTimeOffset.UtcNow - lastPongUtc > TimeSpan.FromSeconds(heartbeatSeconds * 2 + 10))
                                {
                                    heartbeatCts.Cancel();
                                    break;
                                }

                                await SendTextAsync(ws, WsProtocol.BuildClientPingFrame(), heartbeatCts.Token);
                            }
                        }, heartbeatCts.Token);
                        break;

                    case WsFrame.Pong:
                        lastPongUtc = DateTimeOffset.UtcNow;
                        break;

                    case WsFrame.Resumed resumed:
                        if (resumed.ThroughSequence > _sequenceGetter())
                        {
                            _sequenceSetter(resumed.ThroughSequence);
                        }
                        break;

                    case WsFrame.ResyncRequired resync:
                        _sequenceSetter(resync.LatestSequence);
                        ResyncRequested?.Invoke(resync.LatestSequence);
                        break;

                    case WsFrame.Event ev:
                        if (ev.Sequence > _sequenceGetter())
                        {
                            _sequenceSetter(ev.Sequence);
                        }
                        EventReceived?.Invoke(ev);
                        break;

                    case WsFrame.ServerError err:
                        if (!err.Retryable)
                        {
                            throw new PulseProtocolException($"WebSocket 错误 ({err.Code}): {err.Message}");
                        }
                        break;
                }
            }
        }
        finally
        {
            heartbeatCts.Cancel();
            if (heartbeatTask is not null)
            {
                try { await heartbeatTask; } catch { /* ignore */ }
            }

            if (ws.State == WebSocketState.Open)
            {
                try
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None);
                }
                catch
                {
                    // Ignore close failure.
                }
            }
        }
    }

    private static async Task<string?> ReceiveTextMessageAsync(ClientWebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static Task SendTextAsync(ClientWebSocket ws, string payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        return ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    public static TimeSpan ComputeBackoffDelay(int attempt)
    {
        var seconds = Math.Min(30, Math.Pow(2, Math.Clamp(attempt, 0, 5)));
        return TimeSpan.FromSeconds(seconds);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _loopCts?.Dispose();
    }
}
