namespace RumDice.Framework;

// 绑定后的调用完成返回值转换，业务方法不接收渲染器。
internal delegate ValueTask<IReadOnlyList<BotAction>> CompiledHandler(object service, Post? post, Context context, CancellationToken token);
