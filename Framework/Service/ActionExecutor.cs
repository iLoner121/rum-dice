namespace RumDice.Framework;

/// <summary>按动作类型分发，先检查整批动作，再将文本交给发送队列。</summary>
public sealed class ActionExecutor(IMessageSender sender) {
    internal ValueTask ExecuteAsync(IReadOnlyList<BotAction> actions, Target? defaultTarget, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return SubmitAsync(Prepare(actions, defaultTarget, null), token);
    }

    internal static List<Reply> Prepare(IReadOnlyList<BotAction> actions, Target? defaultTarget, ReplyDefinition? definition) {
        var replyList = new List<Reply>(actions.Count);
        foreach (var action in actions) {
            switch (action) {
                case null:
                    continue;

                case Reply reply:
                    if (reply.Target is null) {
                        if (defaultTarget is null)
                            throw new InvalidOperationException("没有消息来源，发送动作必须指定目标");
                        reply = reply with { Target = defaultTarget };
                    }
                    if (reply.Data is { } data) {
                        if (definition == null || definition.RequiredTable.Any(n => !data.ValueTable.ContainsKey(n)))
                            throw new RenderException(ReplyFailureType.MissingField);
                    } else {
                        ArgumentNullException.ThrowIfNull(reply.Text);
                    }
                    replyList.Add(reply);
                    break;

                default:
                    throw new NotSupportedException($"不支持的动作类型 {action.GetType().FullName}");
            }
        }

        return replyList;
    }

    internal ValueTask SubmitAsync(List<Reply> replyList, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (replyList.Exists(r => r.Text == null))
            throw new InvalidOperationException("不能发送未渲染的数据回复");
        return replyList.Count == 0 ? ValueTask.CompletedTask : sender.SendMessageAsync(replyList, token);
    }
}
