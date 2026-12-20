namespace RumDice.Framework;

public interface IMessageSender {
    ValueTask SendMessageAsync(string text, Message source, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(Reply send, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(IReadOnlyList<Reply> sends, CancellationToken cancellationToken = default);
}
