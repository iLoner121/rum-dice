namespace RumDice.Framework;

internal enum HandlerReplyKind {
    None,
    Text,
    SingleSend,
    SendBatch
}

/// <summary>消息和事件的统一回复结果，默认值表示无需回复。</summary>
internal readonly record struct HandlerReply(
    HandlerReplyKind Kind,
    string? Text = null,
    Send? Single = null,
    IReadOnlyList<Send>? Batch = null);

// 编译后的委托由调用方传入模块实例，业务方法按需接收参数。
internal delegate ValueTask<HandlerReply> CompiledHandler(object service, Post? post, CancellationToken token);
internal delegate ValueTask<string> CompiledInnerService(object service, string expression, CancellationToken token);
internal delegate ValueTask CompiledScheduleHandler(object service, Post? post, CancellationToken token);
