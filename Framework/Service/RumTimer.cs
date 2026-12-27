using System.Globalization;

namespace RumDice.Framework;

public sealed class RumTimer(
    ModuleExecutor executor,
    IRumLogger logger,
    ReplyNaming naming,
    RenderLimits limits,
    ReplyRenderer renderer) : IRumTimer, IDisposable {
    private readonly object _syncLock = new();
    private volatile bool _closed;
    private IReadOnlyList<TimerItem> _scheduleTable = Array.Empty<TimerItem>();
    private readonly List<TimerItem> _actionTable = [];
    private Timer? _timer;

    /// <summary>准备模块定时任务，保留未重载来源的触发记录。</summary>
    public IReadOnlyList<TimerItem> PrepareSchedules(IReadOnlyList<TimerRule> ruleTable) {
        // 按规则引用复用计次状态，避免已耗尽的任务重新触发。
        var current = new Dictionary<TimerRule, TimerItem>(ReferenceEqualityComparer.Instance);
        lock (_syncLock) {
            foreach (var item in _scheduleTable)
                current.Add(item.Rule!, item);
        }

        var prepared = new List<TimerItem>(ruleTable.Count);
        foreach (var rule in ruleTable) {
            if (current.TryGetValue(rule, out var item)) {
                prepared.Add(item);
                continue;
            }
            prepared.Add(CreateItem(rule, null, rule.IsClock, rule.ClockTime, rule.IntervalSeconds, rule.RepeatCount));
        }
        var paths = new Dictionary<string, ModuleMethod<CompiledHandler>>(StringComparer.Ordinal);
        foreach (var item in prepared) {
            var handler = item.Handler!;
            if (handler.Definition is not { } definition)
                continue;
            if (paths.TryGetValue(definition.Id, out var other) &&
                (other.DeclaringType != handler.DeclaringType || other.Method != handler.Method))
                throw new InvalidOperationException($"定时回复标识冲突 {definition.Id}：{other.Method} / {handler.Method}");
            paths[definition.Id] = handler;
        }
        return prepared.AsReadOnly();
    }

    /// <summary>替换模块定时任务，保留手动注册的回调。</summary>
    public void CommitSchedules(IReadOnlyList<TimerItem> preparedTable) {
        lock (_syncLock)
            _scheduleTable = preparedTable;
    }

    // 校验次数和时间设置，提前解析固定时刻。
    private TimerItem CreateItem(TimerRule? rule, Action? action, bool isClock,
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
        return new TimerItem(rule, action, parsedClock, interval, count, naming, limits, renderer);
    }

    /// <summary>按秒设置回调间隔，次数为 -1 时不限次数。</summary>
    public void SetTimer(Action action, long duration, int remindtime = -1) =>
        AddAction(action, false, null, duration, remindtime);

    /// <summary>在每天指定的本地时刻触发回调。</summary>
    public void SetTimer(Action action, string clock, int remindtime = -1) =>
        AddAction(action, true, clock, 0, remindtime);

    // 单独保存手动回调，使其不受模块卸载影响。
    private void AddAction(Action action, bool isClock, string? clock, long interval, int count) {
        ArgumentNullException.ThrowIfNull(action);
        var item = CreateItem(null, action, isClock, clock, interval, count);
        lock (_syncLock) {
            ObjectDisposedException.ThrowIf(_closed, this);
            _actionTable.Add(item);
        }
    }

    /// <summary>启动定时检查，重复调用不会创建新定时器。</summary>
    public ValueTask StartTimer() {
        lock (_syncLock) {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_timer is not null)
                return ValueTask.CompletedTask;
            _timer = new Timer(state => _ = RunDueFromTimerAsync(DateTimeOffset.Now), null, 10000, 1000);
        }
        return ValueTask.CompletedTask;
    }

    // 关闭轮询时让已开始的回调自行结束。
    private async Task RunDueFromTimerAsync(DateTimeOffset now) {
        try {
            await RunDueAsync(now);
        } catch (Exception ex) {
            logger.Error(ex, "定时任务调度失败");
        }
    }

    /// <summary>同步等待本轮到期任务完成。</summary>
    internal void RunDue(DateTimeOffset now) => RunDueAsync(now).AsTask().GetAwaiter().GetResult();

    /// <summary>在锁内选出到期任务并计次，再逐个等待执行。</summary>
    internal async ValueTask RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        long timestamp = now.ToUnixTimeSeconds();
        var clock = new TimeOnly(now.Hour, now.Minute, now.Second);
        List<TimerItem>? due = null;
        lock (_syncLock) {
            if (_closed)
                return;
            foreach (var item in _scheduleTable)
                Check(item);
            foreach (var item in _actionTable)
                Check(item);
            _actionTable.RemoveAll(item => item.RemainingCount == 0);
        }

        // 回调可能注册新任务或重载模块，须在锁外执行。
        if (due is null)
            return;
        foreach (var item in due) {
            if (_closed)
                return;
            cancellationToken.ThrowIfCancellationRequested();
            try {
                await InvokeItemAsync(item, now, cancellationToken);
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            } catch (Exception ex) {
                var target = item.Handler?.ToString() ?? $"{item.Action!.Method.DeclaringType?.FullName}.{item.Action.Method.Name}";
                logger.Error(ex, $"定时任务执行失败：{target}");
            }
        }

        // 固定时刻防止同秒重复触发，间隔任务按上次触发时间判断。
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

    // 直接执行手动回调，模块方法则在独立作用域内调用。
    private async ValueTask InvokeItemAsync(TimerItem item, DateTimeOffset now, CancellationToken token) {
        if (item.Handler is not { } handler) {
            item.Action!();
            return;
        }

        var rule = item.Rule!;
        var timer = new TimerInfo(rule.IsClock, rule.ClockTime, rule.IntervalSeconds, now.ToUniversalTime());
        var history = executor.CreateHistory(DispatchType.Timer);
        await executor.InvokeAsync(handler, null, history, CallType.Timer,
            new() { [nameof(Context.Timer)] = timer }, token);
    }

    public void Dispose() {
        lock (_syncLock) {
            if (_closed)
                return;
            _closed = true;
            _timer?.Dispose();
            _timer = null;
        }
        logger.Info("RumTimer", "停止定时调度");
    }
}
