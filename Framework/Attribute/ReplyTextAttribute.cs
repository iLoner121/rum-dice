using System.Collections.Immutable;

namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class ReplyTextAttribute(string template, params string[] required) : Attribute {
    public string Template { get; } = template;
    public ImmutableArray<string> RequiredTable { get; } = [.. required];
    public InlineFailure OnInlineFailure { get; set; }
}
