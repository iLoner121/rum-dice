using System.Text.RegularExpressions;

namespace RumDice.Core;

internal sealed class ComplexRule {
    internal MessageRule Rule { get; }
    internal Regex? CompiledRegex { get; }

    internal ComplexRule(MessageRule rule) {
        Rule = rule;
        if (rule.Type == MessageMatchType.Regex) {
            if (rule.PatternTable.Length != 1 || rule.TimeoutMs <= 0)
                throw new ArgumentException($"{rule.SourceId}/{rule.Method.Name} 的正则规则或超时无效");
            var options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
            if (!rule.CaseSensitive)
                options |= RegexOptions.IgnoreCase;
            CompiledRegex = new Regex(rule.PatternTable[0], options, TimeSpan.FromMilliseconds(rule.TimeoutMs));
        } else if (rule.Type is not (MessageMatchType.Suffix or MessageMatchType.Contains or MessageMatchType.ContainsAll)) {
            throw new ArgumentOutOfRangeException(nameof(rule), "未知匹配模式");
        }
    }

    internal string? Match(ReadOnlySpan<char> text) {
        if (CompiledRegex is not null) {
            var matches = CompiledRegex.EnumerateMatches(text);
            if (!matches.MoveNext())
                return null;
            var match = matches.Current;
            return text.Slice(match.Index, match.Length).ToString();
        }

        var comparison = Rule.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (string pattern in Rule.PatternTable) {
            if (Rule.Type == MessageMatchType.Suffix) {
                if (text.EndsWith(pattern, comparison) &&
                    (!Rule.WholeWord || text.Length == pattern.Length || char.IsWhiteSpace(text[^(pattern.Length + 1)])))
                    return text[^pattern.Length..].ToString();
                continue;
            }

            int start = IndexOf(text, pattern, comparison, Rule.WholeWord);
            if (Rule.Type == MessageMatchType.ContainsAll) {
                if (start < 0)
                    return null;
            } else if (start >= 0) {
                return text.Slice(start, pattern.Length).ToString();
            }
        }
        return Rule.Type == MessageMatchType.ContainsAll ? text.ToString() : null;
    }

    private static int IndexOf(ReadOnlySpan<char> text, string pattern, StringComparison comparison, bool wholeWord) {
        for (int offset = 0; offset <= text.Length - pattern.Length;) {
            int index = text[offset..].IndexOf(pattern, comparison);
            if (index < 0)
                return -1;
            int start = offset + index;
            int end = start + pattern.Length;
            if (!wholeWord || ((start == 0 || char.IsWhiteSpace(text[start - 1])) &&
                (end == text.Length || char.IsWhiteSpace(text[end]))))
                return start;
            offset = start + 1;
        }
        return -1;
    }
}
