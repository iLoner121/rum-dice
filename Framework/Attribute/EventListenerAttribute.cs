namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class EventListenerAttribute(EventType eventType) : Attribute {
    public EventType EventType { get; } = eventType;
}
