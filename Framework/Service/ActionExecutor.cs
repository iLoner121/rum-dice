namespace RumDice.Framework;

/// <summary>按动作类型分发，先检查整批动作，再将文本交给发送队列。</summary>
public sealed class ActionExecutor(IMessageSender sender) {
    internal ValueTask ExecuteAsync(IReadOnlyList<BotAction> actions, Target? defaultTarget, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (actions.Count == 0)
            return ValueTask.CompletedTask;

        var sends = new List<Send>(actions.Count);
        foreach (var action in actions) {
            switch (action) {
                case null:
                    continue;

                case Send send:
                    if (send.Target is null) {
                        if (defaultTarget is null)
                            throw new InvalidOperationException("没有消息来源，发送动作必须指定目标");
                        send = send with { Target = defaultTarget };
                    }
                    sends.Add(send);
                    break;

                default:
                    throw new NotSupportedException($"不支持的动作类型 {action.GetType().FullName}");
            }
        }

        return sends.Count == 0 ? ValueTask.CompletedTask : sender.SendMessageAsync(sends, token);
    }
}
