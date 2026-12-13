using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MatchCenter(IRumLogger logger) {
    private MatchIndex _index = new([], []);

    internal MatchIndex Prepare(IReadOnlyCollection<ModuleSource> sourceTable) {
        var groupTable = sourceTable
            .SelectMany(source => source.Bundle.MessageRuleTable
                .InDeclarationOrder(r => r.DeclaringType, r => r.Method))
            .GroupBy(rule => rule.Priority)
            .OrderBy(group => group.Key)
            .Select(group => new PriorityGroup(group))
            .ToImmutableArray();

        var innerTable = new Dictionary<string, InnerServiceRule>(StringComparer.OrdinalIgnoreCase);
        var innerRules = sourceTable
            .SelectMany(source => source.Bundle.InnerServiceTable
                .InDeclarationOrder(r => r.DeclaringType, r => r.Method));
        foreach (var rule in innerRules) {
            ArgumentException.ThrowIfNullOrWhiteSpace(rule.Prefix);
            if (!innerTable.TryAdd(rule.Prefix, rule))
                throw new InvalidOperationException(
                    $"内置服务前缀 '{rule.Prefix}' 冲突：{innerTable[rule.Prefix].SourceId} 与 {rule.SourceId}");
        }
        return new MatchIndex(groupTable, innerTable.Values.OrderByDescending(r => r.Prefix.Length).ToImmutableArray());
    }

    internal void Commit(MatchIndex nextIndex) => Volatile.Write(ref _index, nextIndex);

    public bool TryMatchMessage(string? message, out MatchResult result, Func<MessageRule, bool>? filter = null) {
        var index = Volatile.Read(ref _index);
        var text = message.AsSpan().Trim();
        result = default;
        if (text.IsEmpty)
            return false;

        foreach (var group in index.PriorityGroupTable) {
            if ((group.ExactTable.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out var exact) ||
                 group.ExactIgnoreCaseTable.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out exact)) &&
                (filter?.Invoke(exact) ?? true)) {
                result = new(exact, text.ToString());
                return true;
            }

            if (PrefixTree.Match(group.PrefixTree, group.PrefixIgnoreCaseTree, text, filter) is { } prefix) {
                result = new(prefix.Rule, text[..prefix.Prefix.Length].ToString());
                return true;
            }

            foreach (var complex in group.ComplexTable) {
                if (filter is not null && !filter(complex.Rule))
                    continue;

                string? matchedText;
                try {
                    matchedText = complex.Match(text);
                } catch (RegexMatchTimeoutException) {
                    logger.Warn("MatchCenter", $"正则匹配超时，跳过 {complex.Rule.SourceId}/{complex.Rule.Method.Name}");
                    continue;
                }
                if (matchedText is not null) {
                    result = new(complex.Rule, matchedText);
                    return true;
                }
            }
        }
        return false;
    }

    public bool TryMatchInnerService(string? expression, [NotNullWhen(true)] out InnerServiceRule? rule) {
        var index = Volatile.Read(ref _index);
        if (!string.IsNullOrWhiteSpace(expression)) {
            foreach (var candidate in index.InnerServiceTable) {
                if (expression.StartsWith(candidate.Prefix, StringComparison.OrdinalIgnoreCase)) {
                    rule = candidate;
                    return true;
                }
            }
        }
        rule = null;
        return false;
    }
}
