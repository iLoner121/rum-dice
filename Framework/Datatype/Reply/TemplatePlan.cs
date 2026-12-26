using System.Collections.Immutable;

namespace RumDice.Framework;

internal sealed record TemplatePlan(ImmutableArray<TemplatePart> PartTable, int RequiredCount);
