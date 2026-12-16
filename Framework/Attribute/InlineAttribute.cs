namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class InlineAttribute(string prefix) : Attribute {
    public string Prefix { get; } = prefix;
}
