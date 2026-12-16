using System.Collections.Immutable;

namespace RumDice.Core;

internal sealed record MatchIndex(
    ImmutableArray<PriorityGroup> PriorityGroupTable,
    ImmutableArray<InlineRule> InlineTable);
