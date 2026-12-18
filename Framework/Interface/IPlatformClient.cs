namespace RumDice.Framework;

public interface IPlatformClient {
    Platform Platform { get; }
    string ConnectionId => Platform.ToConnectionKey();
    bool IsEnabled { get; }

    ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default);
    ValueTask SendAsync(Send send, CancellationToken cancellationToken = default);
}
