using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace Netwerk.Dashboard;

public sealed class SseHub
{
    private readonly ConcurrentDictionary<Guid, Channel<string>> _clients = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public (Guid Id, ChannelReader<string> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _clients[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_clients.TryRemove(id, out var ch))
        {
            ch.Writer.TryComplete();
        }
    }

    public void Broadcast(string eventName, object payload)
    {
        if (_clients.IsEmpty)
        {
            return;
        }

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var frame = $"event: {eventName}\ndata: {json}\n\n";
        foreach (var ch in _clients.Values)
        {
            ch.Writer.TryWrite(frame);
        }
    }
}
