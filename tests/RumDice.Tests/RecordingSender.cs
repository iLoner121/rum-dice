using RumDice.Framework;

namespace RumDice.Tests;

public sealed class RecordingSender {
    public List<Send> Sent { get; } = new();
    public Exception? Failure { get; set; }
    public IMessageSender Client => InterfaceStub.Create<IMessageSender>((method, args) => {
        if (method.Name != nameof(IMessageSender.SendMessageAsync))
            throw new InvalidOperationException($"Unexpected send overload: {method}");
        if (Failure is not null) return new ValueTask(Task.FromException(Failure));
        switch (args![0]) {
            case IReadOnlyList<Send> sends:
                Sent.AddRange(sends);
                break;
            case Send send:
                Sent.Add(send);
                break;
            case string text:
                Sent.Add(new Send { Text = text, Target = ((Message)args[1]!).Target });
                break;
            default:
                throw new InvalidOperationException($"Unexpected send overload: {method}");
        }
        return ValueTask.CompletedTask;
    });
}
