namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class CommandMatchAttribute(params string[]? names) : Attribute {
    public string[] PatternTable { get; } = names ?? [];
    public bool AllowBare { get; set; }
    public bool RequireSeparator { get; set; }
    public bool CaseSensitive { get; set; }
}
