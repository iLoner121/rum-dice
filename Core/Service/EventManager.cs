using System.Collections.Frozen;
using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class EventManager(
    MatchCenter matchCenter,
    IServiceScopeFactory scopeFactory,
    IRumLogger logger,
    IMessageSender sender) {
    private FrozenDictionary<AllType, ImmutableArray<EventBinding>> _listenerTable =
        FrozenDictionary<AllType, ImmutableArray<EventBinding>>.Empty;

    /// <summary>按事件类型分组，保留各来源的监听顺序。</summary>
    internal FrozenDictionary<AllType, ImmutableArray<EventBinding>> PrepareListeners(
        IReadOnlyCollection<ModuleSource> sourceTable) =>
        sourceTable
            .SelectMany(source => source.Bundle.EventTable)
            .GroupBy(binding => binding.EventType)
            .ToFrozenDictionary(group => group.Key, group => group.ToImmutableArray());

    /// <summary>发布新监听表，已开始的分发沿用原表。</summary>
    internal void CommitListeners(FrozenDictionary<AllType, ImmutableArray<EventBinding>> nextTable) =>
        Volatile.Write(ref _listenerTable, nextTable);

    /// <summary>依次等待同一事件的所有监听器。</summary>
    public async ValueTask HandleEvent(AllType type, Post? post = null, CancellationToken cancellationToken = default) {
        if (!Volatile.Read(ref _listenerTable).TryGetValue(type, out var listeners)) {
            cancellationToken.ThrowIfCancellationRequested();
            logger.Debug("EventManager", $"事件{type}无对应监听");
            return;
        }
        logger.Info("EventManager", $"已接到{type}类型事件，开始分发");
        foreach (var binding in listeners)
            await InvokeAsync(binding.Handler, post, cancellationToken);
    }

    /// <summary>仅匹配允许群聊的规则。</summary>
    public ValueTask HandleGroupMessage(Post post, CancellationToken cancellationToken = default) =>
        HandleMessage(post, static rule => (rule.Scope & ChatScope.Group) != 0, cancellationToken);

    /// <summary>仅匹配允许私聊的规则。</summary>
    public ValueTask HandlePrivateMessage(Post post, CancellationToken cancellationToken = default) =>
        HandleMessage(post, static rule => (rule.Scope & ChatScope.Private) != 0, cancellationToken);

    // 直接执行命中规则绑定的方法，避免重载后取到新方法。
    private ValueTask HandleMessage(Post post, Func<MessageRule, bool> filter, CancellationToken token) {
        if (post is not BaseMsg msg || !matchCenter.TryMatchMessage(msg.Msg, out var result, filter)) {
            token.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        return InvokeAsync(result.Rule.Handler, post, token);
    }

    // 在同一作用域内完成模块调用和回复提交。
    private async ValueTask InvokeAsync(ModuleMethod<CompiledHandler> handler, Post? post, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        try {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = handler.Resolve(scope);
            var reply = await handler.Invoker(service, post, token);
            await ReplyAsync(reply, post, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception ex) {
            logger.Error(ex, $"调用接口服务失败：{handler}");
        }
    }

    // 文本回复沿用消息来源，Send 自带发送目标。
    private ValueTask ReplyAsync(HandlerReply reply, Post? post, CancellationToken token) {
        // 模块可能未声明取消令牌，发送前再检查一次。
        token.ThrowIfCancellationRequested();
        return reply.Kind switch {
            HandlerReplyKind.Text when post is null => throw new InvalidOperationException("没有消息来源，无法发送文本回复"),
            HandlerReplyKind.Text => sender.SendMessageAsync(reply.Text!, post, token),
            HandlerReplyKind.SingleSend => sender.SendMessageAsync(reply.Single!, token),
            HandlerReplyKind.SendBatch => sender.SendMessageAsync(reply.Batch!, token),
            _ => ValueTask.CompletedTask
        };
    }
}
