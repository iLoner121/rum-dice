namespace RumDice.Framework;

public sealed class Message : Post {
    internal ReplyLink Link { get; }
    public string Id { get; }
    public Sender Sender { get; }
    public ScopeChain ScopeChain { get; }
    public Target Target { get; }
    /// <summary>仅在平台支持向当前发送者单独投递时提供。不可用时不得回退到公开会话。</summary>
    public Target? SenderDirectTarget { get; internal init; }
    public string Text { get; }
    public string RawText {
        get => field ?? Text;
        init;
    }
    public MessageReference? ReplyTo { get; init; }

    public Message(Connection connection, DateTimeOffset timestamp, string id, Sender sender,
        ScopeChain scopeChain, string text, string endpointType, string address) : base(connection, timestamp) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(text);
        if (scopeChain.IsEmpty || scopeChain.Current.Type is ScopeType.Category or ScopeType.Guild)
            throw new ArgumentException("消息必须有当前会话", nameof(scopeChain));
        Id = id;
        Sender = sender;
        ScopeChain = scopeChain;
        Text = text;
        Target = new Target(connection.Platform, connection.Id, endpointType, address);
        Link = new ReplyLink(this);
    }
}
