namespace RumDice.Framework;

/// <summary>连接名在宿主内唯一，账号 ID 由平台提供。</summary>
public sealed record Connection {
    public string Id { get; }
    public Platform Platform { get; }
    public string AccountId { get; }

    public Connection(string id, Platform platform, string accountId) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (platform == Platform.None || !Enum.IsDefined(platform))
            throw new ArgumentOutOfRangeException(nameof(platform));
        Id = id;
        Platform = platform;
        AccountId = accountId;
    }
}
