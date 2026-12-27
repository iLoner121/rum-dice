using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MatchCenter(IRumLogger logger) {
    private MatchIndex _index = new([], []);

    /// <summary>构建消息和内置服务索引，暂不影响当前匹配。</summary>
    internal MatchIndex Prepare(IReadOnlyCollection<ModuleSource> sourceTable) {
        var groupTable = sourceTable
            .SelectMany(source => source.Bundle.MessageRuleTable)
            .GroupBy(rule => rule.Priority)
            .OrderBy(group => group.Key)
            .Select(group => new PriorityGroup(group))
            .ToImmutableArray();

        var innerTable = new Dictionary<string, InlineRule>(StringComparer.OrdinalIgnoreCase);
        var innerRules = sourceTable.SelectMany(source => source.Bundle.InlineTable);
        foreach (var rule in innerRules) {
            ArgumentException.ThrowIfNullOrWhiteSpace(rule.Prefix);
            if (!TemplateParser.ValidName(rule.Prefix))
                throw new InvalidOperationException($"内置服务名称无效 {rule.SourceId} / {rule.Method.Name}");
            if (!innerTable.TryAdd(rule.Prefix, rule))
                throw new InvalidOperationException(
                    $"内置服务前缀 '{rule.Prefix}' 冲突：{innerTable[rule.Prefix].SourceId} 与 {rule.SourceId}");
        }

        // 先尝试长前缀，避免短前缀抢先命中。
        return new MatchIndex(groupTable, innerTable.Values.OrderByDescending(r => r.Prefix.Length).ToImmutableArray());
    }

    /// <summary>切换索引，已开始的查询继续使用原快照。</summary>
    internal void Commit(MatchIndex nextIndex) => Volatile.Write(ref _index, nextIndex);

    /// <summary>会话类型仅用于过滤规则，所有聊天方法都接收 Message。</summary>
    internal ValueTask HandleMessageAsync(Message message, ModuleExecutor executor, CancellationToken token = default,
        CallHistory? history = null) {
        token.ThrowIfCancellationRequested();
        Func<MessageRule, bool>? filter = message.ScopeChain.Current.Type switch {
            ScopeType.Direct => static rule => (rule.Scope & ChatScope.Private) != 0,
            ScopeType.Group or ScopeType.Channel => static rule => (rule.Scope & ChatScope.Group) != 0,
            _ => null
        };
        if (filter is null || !TryMatchMessage(message.Text, out var result, out var command, filter))
            return ValueTask.CompletedTask;

        var match = new MessageMatchInfo(result.MatchedText, command);
        history ??= executor.CreateHistory(DispatchType.Message);
        return executor.InvokeAsync(result.Rule.Handler, message, history, CallType.MessageMatch,
            new() { [nameof(Context.Match)] = match }, token);
    }

    /// <summary>按优先级查找首条通过过滤的规则，保留命中的原文。</summary>
    public bool TryMatchMessage(string? message, out MatchResult result, Func<MessageRule, bool>? filter = null) =>
        TryMatchMessage(message, out result, out _, filter);

    private bool TryMatchMessage(string? message, out MatchResult result, out CommandHit? command,
        Func<MessageRule, bool>? filter) {
        var index = Volatile.Read(ref _index);
        var left = message.AsSpan().TrimStart();
        var text = left.TrimEnd();
        command = null;
        result = default;
        if (text.IsEmpty)
            return false;

        // 同一优先级内依次尝试精确匹配、前缀匹配和复杂规则。
        foreach (var group in index.PriorityGroupTable) {
            if ((group.ExactTable.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out var exact) ||
                 group.ExactIgnoreCaseTable.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out exact)) &&
                (filter?.Invoke(exact) ?? true)) {
                result = new(exact, text.ToString());
                return true;
            }

            if (PrefixTree.Match(group.PrefixTree, group.PrefixIgnoreCaseTree, text, filter) is { } prefix) {
                result = new(prefix.Rule, text[..prefix.Prefix.Length].ToString());
                if (prefix.Alias is { } alias) {
                    int end = message!.Length - left.Length + prefix.Prefix.Length;
                    command = new(alias, prefix.Rule.CommandForm == CommandForm.Marked ? prefix.Prefix[0] : null, end);
                }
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

    /// <summary>忽略大小写，选择匹配前缀最长的内置服务。</summary>
    public bool TryMatchInline(string? expression, [NotNullWhen(true)] out InlineRule? rule) {
        var index = Volatile.Read(ref _index);
        if (!string.IsNullOrWhiteSpace(expression)) {
            foreach (var candidate in index.InlineTable) {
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
