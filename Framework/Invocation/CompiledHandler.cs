namespace RumDice.Framework;

// 编译后的委托由调用方传入模块实例，业务方法按需接收参数。
internal delegate ValueTask<IReadOnlyList<BotAction>> CompiledHandler(object service, Post? post, Context context, CancellationToken token);
