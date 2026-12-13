namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class PriorityAttribute(int value = 3) : Attribute {
    public int Value { get; } = value;
}
