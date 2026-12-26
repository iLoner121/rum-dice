namespace RumDice.Framework;

/// <summary>同一来源的所有分段共享同一个实例，传输层可按实例关联临时回复凭据。</summary>
internal sealed class ReplyLink(Message message) {
    internal Target Target { get; } = message.Target;
    internal string AccountId { get; } = message.Connection.AccountId;
    internal string SenderId { get; } = message.Sender.Id;
    internal string MessageId { get; } = message.Id;
    internal DateTimeOffset Timestamp { get; } = message.Timestamp;
}
