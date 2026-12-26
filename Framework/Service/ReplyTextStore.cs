using System.Collections.Frozen;

namespace RumDice.Framework;

public sealed class ReplyTextStore(DataCenter dataCenter, RuntimeEnv env, IRumLogger logger, RenderLimits limits) {
    private readonly object _loadLock = new();
    private volatile FrozenDictionary<string, TemplatePlan>? _plans;

    internal TemplatePlan Resolve(ReplyDefinition definition) {
        var plan = _plans?.GetValueOrDefault(definition.Id);
        if (plan == null)
            return definition.Plan;
        if (plan.RequiredCount <= definition.RequiredTable.Length)
            return plan;
        logger.Warn("ReplyTable", $"InvalidCandidate handler={definition.Id} 位置引用越界");
        return definition.Plan;
    }

    public void Load() {
        lock (_loadLock) {
            if (_plans != null)
                return;
            var plans = new Dictionary<string, TemplatePlan>(StringComparer.Ordinal);
            if (dataCenter.TryReadFile<ReplyTable>(env.Setting.FileConfig.ReplyTable, out var table) && table != null) {
                int index = 0;
                foreach (var (id, text) in table.Entries) {
                    index++;
                    int offset = 0;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text) ||
                        text.Length > limits.TemplateLength || !TemplateParser.TryParse(text, out var plan, out offset)) {
                        logger.Warn("ReplyTable", $"InvalidCandidate 条目 {index} 位置 {offset}");
                        continue;
                    }
                    plans.Add(id, plan);
                }
            } else {
                logger.Warn("ReplyTable", "未加载有效用户词表，使用内置文案");
            }
            _plans = plans.ToFrozenDictionary(StringComparer.Ordinal);
        }
    }
}
