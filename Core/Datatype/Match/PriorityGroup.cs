using System.Collections.Frozen;
using System.Collections.Immutable;
using RumDice.Framework;

namespace RumDice.Core;

internal sealed class PriorityGroup {
    internal int Priority { get; }
    internal FrozenDictionary<string, MessageRule> ExactTable { get; }
    internal FrozenDictionary<string, MessageRule> ExactIgnoreCaseTable { get; }
    internal PrefixTree PrefixTree { get; }
    internal PrefixTree PrefixIgnoreCaseTree { get; }
    internal ImmutableArray<ComplexRule> ComplexTable { get; }

    // 为同一优先级的规则分别建立精确、前缀和复杂匹配索引。
    internal PriorityGroup(IGrouping<int, MessageRule> group) {
        Priority = group.Key;
        var exact = new PatternRegistry();
        var prefix = new PatternRegistry();
        var complex = ImmutableArray.CreateBuilder<ComplexRule>();
        foreach (var rule in group) {
            if (rule.DeclaringType is null || rule.Method is null)
                throw new InvalidOperationException(
                    $"{rule.SourceId} / {rule.DeclaringType?.FullName}.{rule.Method?.Name}：必须指定模块类型和处理方法");
            if (rule.PatternTable.IsDefaultOrEmpty || rule.PatternTable.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException($"{rule.SourceId}/{rule.Method.Name} 的匹配词不能为空");
            GetMessageParameterType(rule.SourceId, rule);
            switch (rule.Type) {
                case MessageMatchType.Exact:
                    exact.Add(rule);
                    break;
                case MessageMatchType.Prefix:
                    prefix.Add(rule);
                    break;
                default:
                    complex.Add(new ComplexRule(rule));
                    break;
            }
        }

        ExactTable = exact.SensitiveTable.ToFrozenDictionary(StringComparer.Ordinal);
        ExactIgnoreCaseTable = exact.IgnoreCaseTable.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        PrefixTree = BuildTree(prefix.SensitiveTable);
        PrefixIgnoreCaseTree = BuildTree(prefix.IgnoreCaseTable);
        ComplexTable = complex.ToImmutable();
    }

    // 校验聊天范围，返回该范围能保证的消息参数类型。
    internal static Type GetMessageParameterType(string sourceId, MessageRule rule) => rule.Scope switch {
        ChatScope.Group => typeof(GroupMsg),
        ChatScope.Private => typeof(PrivateMsg),
        ChatScope.Both => typeof(BaseMsg),
        _ => throw new InvalidOperationException($"{sourceId} / {rule.Handler}：聊天范围无效：{rule.Scope}")
    };

    private static PrefixTree BuildTree(Dictionary<string, MessageRule> table) =>
        new(table.Select(pair => new PrefixRule(pair.Key, pair.Value.WholeWord, pair.Value)),
            table.Comparer);

    private sealed class PatternRegistry {
        internal Dictionary<string, MessageRule> SensitiveTable { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, MessageRule> IgnoreCaseTable { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MessageRule> _foldedTable = new(StringComparer.OrdinalIgnoreCase);

        // 登记匹配词，拒绝同一索引内的重复和大小写冲突。
        internal void Add(MessageRule rule) {
            var target = rule.CaseSensitive ? SensitiveTable : IgnoreCaseTable;
            foreach (string text in rule.PatternTable) {
                // 只有双方都区分大小写时，才允许仅大小写不同的匹配词共存。
                if (target.TryGetValue(text, out var conflict) ||
                    (_foldedTable.TryGetValue(text, out conflict) && (!rule.CaseSensitive || !conflict.CaseSensitive)))
                    throw new InvalidOperationException(
                        $"优先级 {rule.Priority} 的 {rule.Type} '{text}' 冲突：" +
                        $"{conflict.SourceId}/{conflict.DeclaringType.FullName}.{conflict.Method.Name} 与 " +
                        $"{rule.SourceId}/{rule.DeclaringType.FullName}.{rule.Method.Name}");

                _foldedTable.TryAdd(text, rule);
                target.Add(text, rule);
            }
        }
    }
}
