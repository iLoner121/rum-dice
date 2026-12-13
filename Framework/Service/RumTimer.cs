using System.Globalization;
using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

public sealed class RumTimer(
    IServiceScopeFactory scopeFactory,
    IRumLogger logger) : IRumTimer, IDisposable {
    private readonly object _syncLock = new();
    private IReadOnlyList<TimerItem> _scheduleTable = Array.Empty<TimerItem>();
    private readonly List<TimerItem> _actionTable = [];
    private Timer? _timer;

    public IReadOnlyList<TimerItem> PrepareSchedules(IReadOnlyList<TimerRule> ruleTable) {
        // 未替换的来源沿用同一条规则对象，保留上次触发时间和剩余次数（含已耗尽的任务）。
        var current = new Dictionary<TimerRule, TimerItem>(ReferenceEqualityComparer.Instance);
        lock (_syncLock) {
            foreach (var item in _scheduleTable)
                current.Add(item.Rule!, item);
        }

        var prepared = new List<TimerItem>(ruleTable.Count);
        foreach (var rule in ruleTable) {
            if (rule.Method is null || rule.DeclaringType is null)
                throw new InvalidOperationException($"{rule.SourceId} 的定时任务缺少处理方法或模块类型");
            if (current.TryGetValue(rule, out var item)) {
                prepared.Add(item);
                continue;
            }
            prepared.Add(CreateItem(rule, null, rule.IsClock, rule.ClockTime, rule.IntervalSeconds, rule.RepeatCount));
        }
        return prepared.AsReadOnly();
    }

    public void CommitSchedules(IReadOnlyList<TimerItem> preparedTable) {
        lock (_syncLock)
            _scheduleTable = preparedTable;
    }

    private static TimerItem CreateItem(TimerRule? rule, Action<Post>? action, bool isClock,
        string? clock, long interval, int count) {
        if (count != -1 && count <= 0)
            throw new ArgumentOutOfRangeException(nameof(count), "定时次数必须为正整数或 -1");
        TimeOnly? parsedClock = null;
        if (isClock) {
            if (!TimeOnly.TryParseExact(clock, ["H:mm:ss", "H:mm"], CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
                throw new ArgumentException($"定时时刻无效：{clock}", nameof(clock));
            parsedClock = parsed;
        } else if (interval <= 0) {
            throw new ArgumentOutOfRangeException(nameof(interval), "定时间隔必须大于零");
        }
        return new TimerItem(rule, action, parsedClock, interval, count);
    }

    public void SetTimer(Action<Post> action, long duration, int remindtime = -1) =>
        AddAction(action, false, null, duration, remindtime);

    public void SetTimer(Action<Post> action, string clock, int remindtime = -1) =>
        AddAction(action, true, clock, 0, remindtime);

    private void AddAction(Action<Post> action, bool isClock, string? clock, long interval, int count) {
        ArgumentNullException.ThrowIfNull(action);
        var item = CreateItem(null, action, isClock, clock, interval, count);
        lock (_syncLock)
            _actionTable.Add(item);
    }

    public ValueTask StartTimer() {
        lock (_syncLock)
            _timer ??= new Timer(_ => RunDue(DateTimeOffset.Now), null, 10000, 1000);
        return ValueTask.CompletedTask;
    }

    internal void RunDue(DateTimeOffset now) {
        long timestamp = now.ToUnixTimeSeconds();
        var clock = new TimeOnly(now.Hour, now.Minute, now.Second);
        List<TimerItem>? due = null;
        lock (_syncLock) {
            foreach (var item in _scheduleTable)
                Check(item);
            foreach (var item in _actionTable)
                Check(item);
            _actionTable.RemoveAll(item => item.RemainingCount == 0);
        }

        // 用户代码可能再次注册定时器或重载来源，切勿带锁调用。
        if (due is null)
            return;
        foreach (var item in due) {
            try {
                InvokeMethod(item);
            } catch (Exception ex) {
                logger.Error(ex, $"定时任务执行失败：{item.Rule?.Method.Name ?? item.Action?.Method.Name}");
            }
        }

        void Check(TimerItem item) {
            if (item.RemainingCount == 0)
                return;
            if (item.ParsedClockTime is { } scheduled) {
                if (clock != scheduled || item.LastRunTimestamp == timestamp)
                    return;
            } else if (timestamp - item.LastRunTimestamp < item.IntervalSeconds) {
                return;
            }
            item.LastRunTimestamp = timestamp;
            if (item.RemainingCount > 0)
                item.RemainingCount--;
            (due ??= []).Add(item);
        }
    }

    private void InvokeMethod(TimerItem item) {
        var post = new Post();
        if (item.Rule is not { } rule) {
            item.Action!(post);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var service = rule.Activator.Resolve(scope.ServiceProvider, rule.DeclaringType);
        rule.Method.Invoke(service, rule.Method.GetParameters().Length == 0 ? null : [post]);
    }

    public void Dispose() {
        lock (_syncLock)
            _timer?.Dispose();
    }
}
