namespace RumDice.Core;

internal sealed record PrefixRule(
    string Prefix,
    bool RequireBoundary,
    MessageRule Rule);

/// <summary>构建后只读。沿父节点回退，无需为每条消息收集或排序前缀。</summary>
internal sealed class PrefixTree {
    private sealed class PrefixNode(
        PrefixNode? parent,
        IEqualityComparer<string> comparer) {
        internal Dictionary<string, PrefixNode> ChildTable { get; } = new(comparer);
        internal PrefixRule? Rule { get; set; }
        internal PrefixNode? Parent { get; } = parent;
    }

    private readonly PrefixNode _root;

    internal PrefixTree(
        IEnumerable<PrefixRule> ruleTable,
        IEqualityComparer<string> comparer) {
        _root = new PrefixNode(null, comparer);
        foreach (var rule in ruleTable) {
            var node = _root;
            var text = rule.Prefix.AsSpan();
            while (!text.IsEmpty) {
                var unit = FirstUnit(text).ToString();
                if (!node.ChildTable.TryGetValue(unit, out var next)) {
                    next = new PrefixNode(node, comparer);
                    node.ChildTable.Add(unit, next);
                }
                node = next;
                text = text[unit.Length..];
            }
            node.Rule = rule;
        }
    }

    // 按 Unicode 标量划分，沿用与冲突检查相同的 Ordinal / OrdinalIgnoreCase 比较器。
    private static ReadOnlySpan<char> FirstUnit(ReadOnlySpan<char> text) =>
        text[..(text.Length > 1 && char.IsSurrogatePair(text[0], text[1]) ? 2 : 1)];

    private PrefixNode? Longest(ReadOnlySpan<char> text) {
        var node = _root;
        while (!text.IsEmpty && node.ChildTable.Count > 0) {
            var unit = FirstUnit(text);
            if (!node.ChildTable.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(unit, out var next))
                break;
            node = next;
            text = text[unit.Length..];
        }
        return Terminal(node);
    }

    private static PrefixNode? Terminal(PrefixNode? node) {
        while (node is { Rule: null })
            node = node.Parent;
        return node;
    }

    internal static PrefixRule? Match(PrefixTree sensitive, PrefixTree insensitive, ReadOnlySpan<char> text,
        Func<MessageRule, bool>? filter) {
        var left = sensitive.Longest(text);
        var right = insensitive.Longest(text);
        while (left is not null || right is not null) {
            PrefixRule candidate;
            if (left is not null && (right is null || left.Rule!.Prefix.Length >= right.Rule!.Prefix.Length)) {
                candidate = left.Rule!;
                left = Terminal(left.Parent);
            } else {
                candidate = right!.Rule!;
                right = Terminal(right.Parent);
            }
            int length = candidate.Prefix.Length;
            if (candidate.RequireBoundary && text.Length > length && !char.IsWhiteSpace(text[length]))
                continue;
            if (filter?.Invoke(candidate.Rule) ?? true)
                return candidate;
        }
        return null;
    }
}
