using System.Collections.Frozen;
using System.Collections.Immutable;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class EventManager(ModuleExecutor executor, IRumLogger logger) {
    private FrozenDictionary<EventType, ImmutableArray<EventBinding>> _listenerTable =
        FrozenDictionary<EventType, ImmutableArray<EventBinding>>.Empty;

    /// <summary>按事件类型分组，保留各来源的监听顺序。</summary>
    internal FrozenDictionary<EventType, ImmutableArray<EventBinding>> PrepareListeners(
        IReadOnlyCollection<ModuleSource> sourceTable) =>
        sourceTable
            .SelectMany(source => source.Bundle.EventTable)
            .GroupBy(binding => binding.EventType)
            .ToFrozenDictionary(group => group.Key, group => group.ToImmutableArray());

    /// <summary>发布新监听表，已开始的分发沿用原表。</summary>
    internal void CommitListeners(FrozenDictionary<EventType, ImmutableArray<EventBinding>> nextTable) =>
        Volatile.Write(ref _listenerTable, nextTable);

    /// <summary>依次等待同一事件的所有监听器。</summary>
    public async ValueTask HandleEvent(EventType type, Post? post = null, CancellationToken cancellationToken = default) {
        if (type.ParameterType != post?.GetType())
            throw new ArgumentException($"事件 {type} 的参数不匹配", nameof(post));
        if (!Volatile.Read(ref _listenerTable).TryGetValue(type, out var listeners)) {
            cancellationToken.ThrowIfCancellationRequested();
            logger.Debug("EventManager", $"事件{type}无对应监听");
            return;
        }
        logger.Info("EventManager", $"已接到{type}类型事件，开始分发");
        foreach (var binding in listeners)
            await executor.InvokeAsync(binding.Handler, post, cancellationToken);
    }
}
