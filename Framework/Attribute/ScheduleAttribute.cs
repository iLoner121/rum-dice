namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ScheduleAttribute : Attribute {
    public bool IsClock { get; }
    public long IntervalSeconds { get; }
    public string? ClockTime { get; }
    public int RepeatCount { get; }

    public ScheduleAttribute(
        long intervalSeconds,
        int repeatCount = -1) {
        IntervalSeconds = intervalSeconds;
        RepeatCount = repeatCount;
    }

    public ScheduleAttribute(
        string clockTime,
        int repeatCount = -1) {
        IsClock = true;
        ClockTime = clockTime;
        RepeatCount = repeatCount;
    }
}
