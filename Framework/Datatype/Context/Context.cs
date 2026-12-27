namespace RumDice.Framework;

/// <summary>当前调用的固定视图。历史只保存调用标识与状态，不保存参数。</summary>
public sealed class Context {
    internal CallHistory History { get; }
    private readonly CallHistory.Frame _frame;

    internal Context(CallHistory history, CallHistory.Frame frame, Dictionary<string, object?>? extra) {
        History = history;
        _frame = frame;
        Match = extra?.GetValueOrDefault(nameof(Match)) as MessageMatchInfo;
        EventType = extra?.GetValueOrDefault(nameof(EventType)) as EventType?;
        Timer = extra?.GetValueOrDefault(nameof(Timer)) as TimerInfo;
        InlineExpression = extra?.GetValueOrDefault(nameof(InlineExpression)) as string;
    }

    public Guid TraceId => History.TraceId;
    public DispatchType RootType => History.RootType;
    public Call Current => _frame.Entry;
    public Call? Parent => _frame.Parent?.Entry;
    public bool IsTruncated => History.IsTruncated;
    public IReadOnlyList<Call> Calls => History.Snapshot(_frame);
    public MessageMatchInfo? Match { get; }
    public EventType? EventType { get; }
    public TimerInfo? Timer { get; }
    public string? InlineExpression { get; }
    public bool TryGetCall(long id, out Call? entry) => History.TryGet(_frame, id, out entry);

    internal CallHistory.Frame FrameFor(CallHistory history) =>
        history == History ? _frame : throw new ArgumentException("父调用必须属于同一次分发");

    internal void Finish(CallStatusType status) => History.Finish(_frame, status);
}
