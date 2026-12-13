namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class RegexMatchAttribute(string pattern) : Attribute {
    public string Pattern { get; } = pattern;
    public bool CaseSensitive { get; set; }
    public int TimeoutMs { get; set; } = 200;
}
