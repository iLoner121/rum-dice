namespace RumDice.Framework;

public sealed record TimerInfo(bool IsClock, string? ClockTime, long IntervalSeconds, DateTimeOffset TriggeredAt);
