namespace RumDice.Framework;

/// <summary>只执行已准备好的动作，不改写动作内容。</summary>
public sealed class ActionExecutor(IMessageSender sender) {
    internal ValueTask ExecuteAsync(IReadOnlyList<BotAction> actions, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (actions.Count == 0)
            return ValueTask.CompletedTask;

        // 当前只有发信动作，整批提交以保留顺序和发送前检查。
        if (actions is IReadOnlyList<Reply> replies)
            return sender.SendMessageAsync(replies, token);

        var batch = new List<Reply>(actions.Count);
        foreach (var action in actions) {
            if (action is not Reply reply)
                throw new NotSupportedException($"不支持的动作类型 {action.GetType().FullName}");
            batch.Add(reply);
        }
        return sender.SendMessageAsync(batch, token);
    }
}
