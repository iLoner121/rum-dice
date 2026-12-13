namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class KeyWordMatchAttribute(params string[]? keywords) : Attribute {
    public string[] PatternTable { get; } = keywords ?? [];
    public MatchMode Mode { get; set; }
    public bool WholeWord { get; set; }
    public bool CaseSensitive { get; set; }
}
