namespace RumDice.Framework;

internal readonly record struct CommandHit(string Alias, char? Prefix, int End);
