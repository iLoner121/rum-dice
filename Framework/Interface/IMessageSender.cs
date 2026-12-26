namespace RumDice.Framework;

public interface IMessageSender {
    ValueTask SendMessageAsync(string text, Message source, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(Reply reply, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(IReadOnlyList<Reply> replyList, CancellationToken cancellationToken = default);
}
