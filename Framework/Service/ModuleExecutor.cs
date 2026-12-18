using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

/// <summary>在独立作用域内调用模块方法，等待执行和动作提交完成。</summary>
public sealed class ModuleExecutor(IServiceScopeFactory scopeFactory, IRumLogger logger, ActionExecutor actions) {
    internal async ValueTask InvokeAsync(ModuleMethod<CompiledHandler> handler, Post? post, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        try {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = handler.Resolve(scope);
            var result = await handler.Invoker(service, post, token);
            await actions.ExecuteAsync(result, (post as Message)?.Target, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception ex) {
            logger.Error(ex, $"调用模块方法失败：{handler}");
        }
    }

    // 模板在发送过程中求值，只返回替换文本，避免再次依赖发送服务。
    internal static async ValueTask<string> InvokeInlineAsync(ModuleMethod<CompiledInline> handler,
        IServiceScopeFactory factory, string expression, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        await using var scope = factory.CreateAsyncScope();
        var service = handler.Resolve(scope);
        return await handler.Invoker(service, expression, token);
    }
}
