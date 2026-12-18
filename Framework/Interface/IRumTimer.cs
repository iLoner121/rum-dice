namespace RumDice.Framework;

public interface IRumTimer {
    ValueTask StartTimer();
    void SetTimer(Action action, long duration, int remindtime = -1);
    void SetTimer(Action action, string clock, int remindtime = -1);

    IReadOnlyList<TimerItem> PrepareSchedules(IReadOnlyList<TimerRule> ruleTable);
    void CommitSchedules(IReadOnlyList<TimerItem> preparedTable);
}
