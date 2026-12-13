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

    internal PriorityGroup(IGrouping<int, MessageRule> group) {
        Priority = group.Key;
        var exact = new PatternRegistry();
        var prefix = new PatternRegistry();
        var complex = ImmutableArray.CreateBuilder<ComplexRule>();
        foreach (var rule in group) {
            if (rule.PatternTable.IsDefaultOrEmpty || rule.PatternTable.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException($"{rule.SourceId}/{rule.Method.Name} 的匹配词不能为空");
            if ((rule.Scope & ChatScope.Both) == 0 || (rule.Scope & ~ChatScope.Both) != 0)
                throw new InvalidOperationException($"{rule.SourceId}/{rule.Method.Name} 的聊天范围无效");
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

    private static PrefixTree BuildTree(Dictionary<string, MessageRule> table) =>
        new(table.Select(pair => new PrefixRule(pair.Key, pair.Value.WholeWord, pair.Value)),
            table.Comparer);

    private sealed class PatternRegistry {
        internal Dictionary<string, MessageRule> SensitiveTable { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, MessageRule> IgnoreCaseTable { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MessageRule> _foldedTable = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(MessageRule rule) {
            var target = rule.CaseSensitive ? SensitiveTable : IgnoreCaseTable;
            foreach (string text in rule.PatternTable) {
                // 双方都区分大小写时才允许不同拼写；同一方法重复声明也必须报错。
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
