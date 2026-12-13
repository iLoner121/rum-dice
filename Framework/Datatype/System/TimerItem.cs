namespace RumDice.Framework;

/// <summary>每个声明独立计次，运行状态只由 RumTimer 在锁内更新。</summary>
public sealed class TimerItem {
    internal TimerRule? Rule { get; }
    internal Action<Post>? Action { get; }
    internal TimeOnly? ParsedClockTime { get; }
    internal long IntervalSeconds { get; }
    internal long LastRunTimestamp { get; set; }
    internal int RemainingCount { get; set; }

    internal TimerItem(
        TimerRule? rule,
        Action<Post>? action,
        TimeOnly? clock,
        long interval,
        int count) {
        Rule = rule;
        Action = action;
        ParsedClockTime = clock;
        IntervalSeconds = interval;
        RemainingCount = count;
        LastRunTimestamp = clock is not null ? 0 : DateTimeOffset.Now.ToUnixTimeSeconds();
    }
}
