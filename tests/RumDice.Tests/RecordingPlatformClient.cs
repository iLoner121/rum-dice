using RumDice.Framework;

namespace RumDice.Tests;

internal sealed class RecordingPlatformClient(Platform platform, bool enabled = true) : IPlatformClient {
    public Platform Platform => platform;
    public string ConnectionId { get; init; } = platform.ToConnectionKey();
    public bool IsEnabled => enabled;
    public int Starts { get; private set; }
    public Action<Post>? OnReceived { get; private set; }
    public List<Reply> Sent { get; } = [];
    public Func<Reply, ValueTask>? BeforeSend { get; init; }

    public ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        Starts++;
        OnReceived = onReceived;
        return ValueTask.CompletedTask;
    }

    public async ValueTask SendAsync(Reply reply, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (BeforeSend is not null)
            await BeforeSend(reply);
        Sent.Add(reply);
    }
}
