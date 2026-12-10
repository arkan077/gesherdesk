using System.Net.WebSockets;
using System.Text.Json;

namespace GesherDesk;

/// <summary>A WebSocket connection to the relay server. Events fire on a background thread.</summary>
public sealed class RelayConnection : IDisposable
{
    readonly ClientWebSocket _ws = new();
    readonly SemaphoreSlim _sendLock = new(1, 1);
    readonly CancellationTokenSource _cts = new();
    int _closed;

    public event Action<JsonElement>? TextMessage;
    public event Action<byte[]>? BinaryMessage;
    public event Action<string>? Closed;

    public bool IsOpen => _ws.State == WebSocketState.Open;

    public async Task ConnectAsync(string url)
    {
        _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _ws.ConnectAsync(new Uri(url), timeout.Token);
        _ = Task.Run(ReceiveLoop);
        _ = Task.Run(HeartbeatLoop);
    }

    // An application-level message every 30 s keeps hosted relays (which may idle out
    // connections that only carry WebSocket control frames) from dropping us.
    async Task HeartbeatLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), _cts.Token).ConfigureAwait(false);
                await SendJsonAsync(new { type = "ping" }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public Task SendJsonAsync(object message) =>
        SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text);

    public async Task SendAsync(byte[] data, WebSocketMessageType type)
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_ws.State == WebSocketState.Open)
                await _ws.SendAsync(new ArraySegment<byte>(data), type, true, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The receive loop reports the disconnect.
        }
        finally
        {
            _sendLock.Release();
        }
    }

    async Task ReceiveLoop()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        string reason = "החיבור לשרת נסגר";
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                var result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;

                var data = message.ToArray();
                message.SetLength(0);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    BinaryMessage?.Invoke(data);
                }
                else
                {
                    JsonElement element;
                    try
                    {
                        using var doc = JsonDocument.Parse(data);
                        element = doc.RootElement.Clone();
                    }
                    catch (JsonException) { continue; }
                    TextMessage?.Invoke(element);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            reason = ex.Message;
        }
        if (Interlocked.Exchange(ref _closed, 1) == 0) Closed?.Invoke(reason);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _closed, 1);
        try { _cts.Cancel(); } catch { }
        try { _ws.Abort(); } catch { }
        _ws.Dispose();
    }
}

static class JsonExt
{
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    public static double Num(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDouble() : 0;
}
