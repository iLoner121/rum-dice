using RumDice.Framework;

namespace RumDice.Core;

public sealed record ModuleBundle(
    string SourceId,
    IReadOnlyList<MessageRule> MessageRuleTable,
    IReadOnlyList<InnerServiceRule> InnerServiceTable,
    IReadOnlyList<EventBinding> EventTable,
    IReadOnlyList<TimerRule> TimerTable);
