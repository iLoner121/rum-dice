namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ExactMatchAttribute(params string[]? texts) : Attribute {
    public string[] PatternTable { get; } = texts ?? [];
    public bool CaseSensitive { get; set; }
}
