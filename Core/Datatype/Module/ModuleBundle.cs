using RumDice.Framework;

namespace RumDice.Core;

public sealed record ModuleBundle(
    string SourceId,
    IReadOnlyList<MessageRule> MessageRuleTable,
    IReadOnlyList<InlineRule> InlineTable,
    IReadOnlyList<EventBinding> EventTable,
    IReadOnlyList<TimerRule> TimerTable);
