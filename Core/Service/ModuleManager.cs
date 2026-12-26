using RumDice.Framework;

namespace RumDice.Core;

/// <summary>按来源管理模块及其匹配、监听和定时规则。</summary>
public sealed class ModuleManager(
    MatchCenter matchCenter,
    EventManager eventManager,
    IRumTimer rumTimer,
    ReplyRenderer renderer,
    ReplyNaming naming,
    RenderLimits limits) {
    private readonly object _syncLock = new();
    private OrderedDictionary<string, ModuleSource> _sourceTable = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> LoadedSourceTable {
        get {
            lock (_syncLock)
                return _sourceTable.Keys.ToArray();
        }
    }

    /// <summary>加载新来源，拒绝重复注册。</summary>
    public void Load(ModuleBundle bundle, IModuleActivator? activator = null) =>
        Register(bundle, activator, reload: false);

    /// <summary>替换已有来源，保留注册顺序，默认沿用原激活器。</summary>
    public void Reload(ModuleBundle bundle, IModuleActivator? activator = null) =>
        Register(bundle, activator, reload: true);

    /// <summary>移除来源及其规则，来源不存在时返回 false。</summary>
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

    // 在来源表副本中准备变更，只编译本次传入的模块。
    private void Register(ModuleBundle bundle, IModuleActivator? activator, bool reload) {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundle.SourceId);
        lock (_syncLock) {
            string id = bundle.SourceId;
            bool exists = _sourceTable.TryGetValue(id, out var previous);
            if (reload != exists)
                throw new InvalidOperationException(exists ? $"模块来源已加载：{id}" : $"模块来源未加载：{id}");

            activator ??= previous?.Activator ?? DIModuleActivator.Default;
            var staging = new OrderedDictionary<string, ModuleSource>(_sourceTable, StringComparer.Ordinal) {
                [id] = ModuleSource.Prepare(bundle, activator, renderer, naming, limits)
            };
            Publish(staging);
        }
    }

    // 汇总所有来源，检查跨来源的规则冲突。
    private void Publish(OrderedDictionary<string, ModuleSource> staging) {
        var nextIndex = matchCenter.Prepare(staging.Values);
        var nextListeners = eventManager.PrepareListeners(staging.Values);
        var nextSchedules = rumTimer.PrepareSchedules(staging.Values.SelectMany(s => s.Bundle.TimerTable).ToArray());

        var catalog = new InlineCatalog(nextIndex.InlineTable.Select(r => new InlineBinding(r.SourceId, r.Prefix, r.Handler)));

        // 全部准备成功后依次推送。各入口自行读取当前规则，不等待正在执行的模块。
        rumTimer.CommitSchedules(nextSchedules);
        eventManager.CommitListeners(nextListeners);
        matchCenter.Commit(nextIndex);
        renderer.Catalog = catalog;
        _sourceTable = staging;
    }
}
