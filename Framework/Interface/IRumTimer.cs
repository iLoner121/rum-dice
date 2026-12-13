namespace RumDice.Framework;

public interface IRumTimer {
    ValueTask StartTimer();
    void SetTimer(Action<Post> action, long duration, int remindtime = -1);
    void SetTimer(Action<Post> action, string clock, int remindtime = -1);

    IReadOnlyList<TimerItem> PrepareSchedules(IReadOnlyList<TimerRule> ruleTable);
    void CommitSchedules(IReadOnlyList<TimerItem> preparedTable);
}
