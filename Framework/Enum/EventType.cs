namespace RumDice.Framework;

public enum EventType {
    None = 0,
    MessageReceived = 1,
    Start = 100
}

public static class EventTypeExtensions {
    extension(EventType value) {
        public string? Name => Enum.GetName(value);
        public int Value => (int)value;

        /// <summary>启动没有上报参数。未定义的事件在注册时拒绝。</summary>
        public Type? ParameterType => value switch {
            EventType.Start => null,
            EventType.MessageReceived => typeof(Message),
            _ => throw new ArgumentOutOfRangeException(nameof(value))
        };
    }
}
