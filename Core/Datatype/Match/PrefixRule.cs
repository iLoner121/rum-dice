namespace RumDice.Core;

internal sealed record PrefixRule(
    string Prefix,
    bool RequireBoundary,
    MessageRule Rule);
