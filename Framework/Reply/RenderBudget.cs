using System.Diagnostics;

namespace RumDice.Framework;

/// <summary>每批数据回复共享计量。取消只通知服务，等待实际完成后再释放作用域。</summary>
internal sealed class RenderBudget : IDisposable {
    private readonly CancellationToken _external;
    private readonly CancellationTokenSource _linked;
    private readonly long _start = Stopwatch.GetTimestamp();
    private int _nodes, _calls, _length, _segments;
    internal RenderLimits Limits { get; }
    internal CancellationToken Token => _linked.Token;

    internal RenderBudget(RenderLimits limits, CancellationToken token) {
        Limits = limits;
        _external = token;
        _linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        _linked.CancelAfter(limits.TimeoutMs);
    }

    internal void Check() {
        _external.ThrowIfCancellationRequested();
        if (Token.IsCancellationRequested || Stopwatch.GetElapsedTime(_start).TotalMilliseconds >= Limits.TimeoutMs)
            throw new RenderException(ReplyFailureType.Timeout);
    }

    internal void Node() {
        Check();
        Require(++_nodes <= Limits.Nodes);
    }

    internal void Call() {
        Check();
        Require(++_calls <= Limits.Calls);
    }

    internal void Segment() => Require(++_segments <= Limits.Segments);
    internal void Append(int length) {
        Require(length <= Limits.OutputLength - _length);
        _length += length;
    }

    internal static void Require(bool valid) {
        if (!valid)
            throw new RenderException(ReplyFailureType.LimitExceeded);
    }

    public void Dispose() => _linked.Dispose();
}
