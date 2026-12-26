using RumDice.Framework;

namespace RumDice.Tests;

public sealed class RecordingSender {
    public List<Reply> Sent { get; } = new();
    public Exception? Failure { get; set; }
    public IMessageSender Client => InterfaceStub.Create<IMessageSender>((method, args) => {
        if (method.Name != nameof(IMessageSender.SendMessageAsync))
            throw new InvalidOperationException($"Unexpected send overload: {method}");
        if (Failure is not null) return new ValueTask(Task.FromException(Failure));
        switch (args![0]) {
            case IReadOnlyList<Reply> replyList:
                Sent.AddRange(replyList);
                break;
            case Reply reply:
                Sent.Add(reply);
                break;
            case string text:
                Sent.Add(new Reply { Text = text, Target = ((Message)args[1]!).Target });
                break;
            default:
                throw new InvalidOperationException($"Unexpected send overload: {method}");
        }
        return ValueTask.CompletedTask;
    });
}
