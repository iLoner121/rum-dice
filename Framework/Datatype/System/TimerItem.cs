namespace RumDice.Framework;

/// <summary>每个声明独立计次，运行状态只由 RumTimer 在锁内更新。</summary>
public sealed class TimerItem {
    internal TimerRule? Rule { get; }
    internal ModuleMethod<CompiledHandler>? Handler { get; }
    internal Action? Action { get; }
    internal TimeOnly? ParsedClockTime { get; }
    internal long IntervalSeconds { get; }
    internal long LastRunTimestamp { get; set; }
    internal int RemainingCount { get; set; }

    internal TimerItem(
        TimerRule? rule,
        Action? action,
        TimeOnly? clock,
        long interval,
        int count, ReplyNaming naming, RenderLimits limits, ReplyRenderer renderer) {
        Rule = rule;
        // 独立调用 PrepareSchedules 时，原始规则尚未经过模块注册。
        if (rule is not null)
            Handler = rule.Handler.IsBound && rule.Handler.SourceId == rule.SourceId
                ? rule.Handler : rule.Bind(naming, limits, renderer);
        Action = action;
        ParsedClockTime = clock;
        IntervalSeconds = interval;
        RemainingCount = count;
        // 间隔任务从注册时开始计时，固定时刻任务等待时钟匹配。
        LastRunTimestamp = clock is not null ? 0 : DateTimeOffset.Now.ToUnixTimeSeconds();
    }
}
