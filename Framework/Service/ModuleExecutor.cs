using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

/// <summary>绑定的方法返回完整动作。模块作用域保留到动作提交完成。</summary>
public sealed class ModuleExecutor(IServiceScopeFactory scopeFactory, IRumLogger logger, ActionExecutor actions,
    RenderLimits limits) {
    internal CallHistory CreateHistory(DispatchType type) => new(type, limits.History);

    internal async ValueTask InvokeAsync(ModuleMethod<CompiledHandler> handler, Post? post, CallHistory history,
        CallType type, Dictionary<string, object?> extra, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var context = history.Enter(type, handler.HandlerId, extra);
        string stage = "activation";
        try {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = handler.Resolve(scope);
            stage = "invocation";
            var result = await handler.Invoker(service, post, context, token);
            stage = "execution";
            await actions.ExecuteAsync(result, token);
        } catch (Exception ex) {
            context.Finish(token.IsCancellationRequested ? CallStatusType.Cancelled : CallStatusType.Failed);
            token.ThrowIfCancellationRequested();
            logger.Error(ex, $"调用模块方法失败：{handler} trace={context.TraceId} id={context.Current.Id} stage={stage}");
        }
    }

    internal static async ValueTask<ReplyData?> InvokeInlineAsync(ModuleMethod<CompiledInline> handler,
        IServiceScopeFactory factory, Post? post, string expression, Context context, CancellationToken token) {
        try {
            token.ThrowIfCancellationRequested();
            await using var scope = factory.CreateAsyncScope();
            var result = await handler.Invoker(handler.Resolve(scope), post, expression, context, token);
            context.Finish(CallStatusType.Completed);
            return result;
        } catch {
            context.Finish(token.IsCancellationRequested ? CallStatusType.Cancelled : CallStatusType.Failed);
            throw;
        }
    }
}
