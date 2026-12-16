namespace RumDice.Framework;

/// <summary>平台可识别的投递目标。私信地址可以与发送者 ID 不同。</summary>
public sealed record Target {
    public Platform Platform { get; }
    public string ConnectionId { get; }
    public string EndpointType { get; }
    public string Address { get; }

    public Target(Platform platform, string connectionId, string endpointType, string address) {
        if (platform == Platform.None || !Enum.IsDefined(platform))
            throw new ArgumentOutOfRangeException(nameof(platform));
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointType);
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        Platform = platform;
        ConnectionId = connectionId;
        EndpointType = endpointType.Trim().ToLowerInvariant();
        Address = address;
    }
}
