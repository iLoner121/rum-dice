namespace RumDice.Core;

internal sealed class PrefixRule(string prefix, MessageRule rule) {
    internal string Prefix { get; } = prefix;
    internal MessageRule Rule { get; } = rule;
    internal bool RequireBoundary => Rule.WholeWord;

    // 索引构建时保存注册拼写，分发时无需反查别名表。
    internal string? Alias { get; } = rule.CommandForm switch {
        CommandForm.Marked => prefix[1..],
        CommandForm.Bare => prefix,
        _ => null
    };
}
