namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class EventListenerAttribute(AllType eventType) : Attribute {
    public AllType EventType { get; } = eventType;
}
