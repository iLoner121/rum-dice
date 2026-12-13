namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class InnerServiceAttribute(string prefix) : Attribute {
    public string Prefix { get; } = prefix;
}
