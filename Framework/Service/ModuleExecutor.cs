using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

/// <summary>方法、回复生成和发送分别处理。模块作用域保留到动作提交完成。</summary>
public sealed class ModuleExecutor(IServiceScopeFactory scopeFactory, IRumLogger logger, ActionExecutor actions,
    ReplyRenderer renderer, RenderLimits limits) {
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
            context.Finish(CallStatusType.Completed);
            token.ThrowIfCancellationRequested();
            stage = "preflight";
            var batch = ActionExecutor.Prepare(result, (post as Message)?.Target, handler.Definition);
            if (batch.Count == 0)
                return;
            if (!batch.Exists(r => r.Data != null)) {
                stage = "submission";
                await actions.SubmitAsync(batch, token);
                return;
            }

            stage = "render";
            var ready = new List<Reply>();
            using (var budget = new RenderBudget(limits, token)) {
                for (int i = 0; i < batch.Count; i++) {
                    budget.Check();
                    var reply = batch[i];
                    if (reply.Data == null)
                        ready.Add(reply);
                    else
                        ready.AddRange(await renderer.RenderAsync(handler.Definition!, reply, post, context, history, budget, i));
                }
                budget.Check();
            }
            stage = "submission";
            await actions.SubmitAsync(ready, token);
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
