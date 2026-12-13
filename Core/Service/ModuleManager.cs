using RumDice.Framework;

namespace RumDice.Core;

public sealed class ModuleManager(
    MatchCenter matchCenter,
    EventManager eventManager,
    IRumTimer rumTimer) {
    private readonly object _syncLock = new();
    private OrderedDictionary<string, ModuleSource> _sourceTable = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> LoadedSourceTable {
        get {
            lock (_syncLock)
                return _sourceTable.Keys.ToArray();
        }
    }

    public void Load(ModuleBundle bundle, IModuleActivator? activator = null) =>
        Register(bundle, activator, reload: false);

    public void Reload(ModuleBundle bundle, IModuleActivator? activator = null) =>
        Register(bundle, activator, reload: true);

    public bool Unload(string sourceId) {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        lock (_syncLock) {
            if (!_sourceTable.ContainsKey(sourceId))
                return false;

            var staging = new OrderedDictionary<string, ModuleSource>(_sourceTable, StringComparer.Ordinal);
            staging.Remove(sourceId);
            Publish(staging);
            return true;
        }
    }

    private void Register(ModuleBundle bundle, IModuleActivator? activator, bool reload) {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundle.SourceId);
        lock (_syncLock) {
            string id = bundle.SourceId;
            bool exists = _sourceTable.TryGetValue(id, out var previous);
            if (reload != exists)
                throw new InvalidOperationException(exists ? $"模块来源已加载：{id}" : $"模块来源未加载：{id}");

            // 固定来源、激活器与规则集合。保留已有来源的注册次序，隔离调用方的可变列表。
            activator ??= previous?.Activator ?? DIModuleActivator.Default;
            var bound = new ModuleBundle(id,
                bundle.MessageRuleTable.Select(r => r with { SourceId = id, Activator = activator }).ToArray(),
                bundle.InnerServiceTable.Select(r => r with { SourceId = id, Activator = activator }).ToArray(),
                bundle.EventTable.Select(r => r with { SourceId = id, Activator = activator }).ToArray(),
                bundle.TimerTable.Select(r => r with { SourceId = id, Activator = activator }).ToArray());
            var staging = new OrderedDictionary<string, ModuleSource>(_sourceTable, StringComparer.Ordinal) {
                [id] = new(id, bound, activator)
            };
            Publish(staging);
        }
    }

    private void Publish(OrderedDictionary<string, ModuleSource> staging) {
        var nextIndex = matchCenter.Prepare(staging.Values);
        var nextListeners = eventManager.PrepareListeners(staging.Values);
        var nextSchedules = rumTimer.PrepareSchedules(staging.Values.SelectMany(s => s.Bundle.TimerTable).ToArray());

        // 所有可能失败的校验和索引构造均在发布前完成。
        rumTimer.CommitSchedules(nextSchedules);
        eventManager.CommitListeners(nextListeners);
        matchCenter.Commit(nextIndex);
        _sourceTable = staging;
    }
}
