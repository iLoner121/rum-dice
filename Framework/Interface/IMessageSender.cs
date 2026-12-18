namespace RumDice.Framework;

public interface IMessageSender {
    ValueTask SendMessageAsync(string text, Message source, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(Send send, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(IReadOnlyList<Send> sends, CancellationToken cancellationToken = default);
}
