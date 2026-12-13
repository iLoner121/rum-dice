namespace RumDice.Framework;

public interface IPlatformClient {
    BotType Platform { get; }
    bool IsEnabled { get; }

    ValueTask StartAsync(Action<Post, AllType> onReceived, CancellationToken cancellationToken = default);
    ValueTask SendAsync(Send send, CancellationToken cancellationToken = default);
}
