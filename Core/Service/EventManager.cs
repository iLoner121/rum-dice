using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Reflection;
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

    internal FrozenDictionary<AllType, ImmutableArray<EventBinding>> PrepareListeners(
        IReadOnlyCollection<ModuleSource> sourceTable) {
        var listenerTable = sourceTable
            .SelectMany(source => source.Bundle.EventTable
                .InDeclarationOrder(r => r.DeclaringType, r => r.Method))
            .GroupBy(binding => binding.EventType)
            .ToFrozenDictionary(group => group.Key, group => group.ToImmutableArray());
        foreach (var type in listenerTable.Keys) {
            if (!Enum.IsDefined(type))
                throw new InvalidOperationException($"无效的监听事件类型：{type}");
        }
        return listenerTable;
    }

    internal void CommitListeners(FrozenDictionary<AllType, ImmutableArray<EventBinding>> nextTable) =>
        Volatile.Write(ref _listenerTable, nextTable);

    public async ValueTask HandleEvent(AllType type, Post post) {
        if (!Volatile.Read(ref _listenerTable).TryGetValue(type, out var listeners)) {
            logger.Debug("EventManager", $"事件{type}无对应监听");
            return;
        }
        logger.Info("EventManager", $"已接到{type}类型事件，开始分发");
        foreach (var binding in listeners)
            await Invoke(binding.Activator, binding.DeclaringType, binding.Method, post);
    }

    public void HandleGroupMessage(Post post) =>
        HandleMessage(post, static rule => (rule.Scope & ChatScope.Group) != 0);

    public void HandlePrivateMessage(Post post) =>
        HandleMessage(post, static rule => (rule.Scope & ChatScope.Private) != 0);

    private void HandleMessage(Post post, Func<MessageRule, bool> filter) {
        if (post is BaseMsg msg && matchCenter.TryMatchMessage(msg.Msg, out var result, filter)) {
            var rule = result.Rule;
            _ = Invoke(rule.Activator, rule.DeclaringType, rule.Method, post);
        }
    }

    private async ValueTask Invoke(IModuleActivator activator, Type type, MethodInfo method, Post post) {
        try {
            using var scope = scopeFactory.CreateScope();
            var service = activator.Resolve(scope.ServiceProvider, type);
            switch (method.Invoke(service, [post])) {
                case null:
                    return;
                case string text:
                    await sender.SendMessageAsync(text, post);
                    break;
                case Send send:
                    await sender.SendMessageAsync(send);
                    break;
                case List<Send> batch:
                    await sender.SendMessageAsync(batch);
                    break;
                default:
                    logger.Warn("EventManager", $"该回复接口具备错误的返回格式：{method.Name}");
                    break;
            }
        } catch (Exception ex) {
            logger.Error(ex, $"调用接口服务失败：{type.FullName}.{method.Name}");
        }
    }
}
