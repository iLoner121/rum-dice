namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ChatScopeAttribute(ChatScope scope) : Attribute {
    public ChatScope Scope { get; } = scope;
}
