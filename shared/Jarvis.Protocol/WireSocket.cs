using System.Net.WebSockets;
using System.Text.Json;
namespace Jarvis.Protocol;

/// <summary>One receiver, serialized sends, bounded fragmented frames. No compression for secret-bearing traffic.</summary>
public sealed class WireSocket(WebSocket socket, CancellationToken connectionLifetime)
{
    public WireSocket(WebSocket socket) : this(socket, CancellationToken.None) { }

    public const int MaxMessageBytes = 8 * 1024 * 1024;
    private readonly SemaphoreSlim _send = new(1, 1);
    public WebSocketState State => socket.State;

    public async Task SendAsync(WireMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, WireJson.Options);
        if (bytes.Length > MaxMessageBytes) throw new InvalidDataException("Message exceeds 8 MiB.");
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Once a frame has started, cancelling ManagedWebSocket.SendAsync aborts the entire
            // socket. A prompt may cancel its queued send, but only transport shutdown or a stalled
            // write may interrupt the committed frame shared by all sessions on this device.
            using var frame = CancellationTokenSource.CreateLinkedTokenSource(connectionLifetime);
            frame.CancelAfter(TimeSpan.FromSeconds(30));
            await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, frame.Token)
                .ConfigureAwait(false);
        }
        finally { _send.Release(); }
    }

    public async Task<WireMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        using var data = new MemoryStream();
        var buffer = new byte[16 * 1024];
        ValueWebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            if (part.MessageType != WebSocketMessageType.Text)
                throw new InvalidDataException("Only JSON text frames are supported.");
            if (data.Length + part.Count > MaxMessageBytes)
                throw new InvalidDataException("Message exceeds 8 MiB.");
            data.Write(buffer, 0, part.Count);
        } while (!part.EndOfMessage);
        var message = JsonSerializer.Deserialize<WireMessage>(data.GetBuffer().AsSpan(0, (int)data.Length), WireJson.Options)
            ?? throw new InvalidDataException("Empty message.");
        if (message.Version != 1) throw new InvalidDataException("Unsupported Jarvis wire version.");
        return message;
    }

    public void Abort()
    {
        try { socket.Abort(); }
        catch (ObjectDisposedException) { /* Concurrent peer disposal is already terminal. */ }
    }
}
