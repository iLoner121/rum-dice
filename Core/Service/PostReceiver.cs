using RumDice.Framework;

namespace RumDice.Core;

public sealed class PostReceiver(RuntimeEnv env, EventManager eventManager, MatchCenter matchCenter,
    ModuleExecutor executor, IRumLogger logger) : IDisposable {
    private readonly Queue<Post> _recvQueue = new();
    private readonly Lock _gate = new();
    private volatile bool _closed;
    private Timer? _recvTimer;
    private int _isProcessing;

    /// <summary>将平台上报放入收信队列。</summary>
    public void Enqueue(Post post) {
        if (post is null) {
            logger.Error(new ArgumentNullException(nameof(post)), "加入收信队列失败");
            return;
        }
        lock (_gate) {
            if (!_closed)
                _recvQueue.Enqueue(post);
        }
    }

    /// <summary>启动定时收信，重复调用不会创建新定时器。</summary>
    public void Start() {
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_closed, this);
            _recvTimer ??= new Timer(_ => ProcessPending(), null, 1000, env.Setting.UserConfig.RecvWakeDuration);
        }
    }

    /// <summary>停止定时收信，保留队列中尚未处理的事件。</summary>
    public void Stop() {
        lock (_gate) {
            _recvTimer?.Dispose();
            _recvTimer = null;
        }
    }

    public void Dispose() {
        int queued;
        lock (_gate) {
            if (_closed)
                return;
            _closed = true;
            Stop();
            queued = _recvQueue.Count;
            _recvQueue.Clear();
        }
        logger.Info("PostReceiver", $"停止收信，未处理 {queued}");
    }

    /// <summary>按入队顺序派发事件，避免多个定时回调同时取信。</summary>
    internal void ProcessPending() {
        if (Interlocked.CompareExchange(ref _isProcessing, 1, 0) != 0)
            return;

        try {
            while (true) {
                if (ThreadPool.ThreadCount > env.Setting.UserConfig.MaxThreadCount) {
                    lock (_gate) {
                        if (_recvQueue.Count == 0)
                            return;
                    }
                    Thread.Sleep(100);
                }

                Post? item;
                lock (_gate) {
                    if (_closed || !_recvQueue.TryDequeue(out item))
                        return;
                }
                if (!_closed)
                    _ = DispatchAsync(item);
            }
        } finally {
            Volatile.Write(ref _isProcessing, 0);
        }
    }

    // 同一条消息的监听先于匹配，不等待其他消息。
    internal async ValueTask DispatchAsync(Post post, CancellationToken token = default) {
        try {
            if (post is Message message) {
                var history = executor.CreateHistory(DispatchType.Message);
                await eventManager.HandleEvent(EventType.MessageReceived, message, history, token);
                if (!_closed)
                    await matchCenter.HandleMessageAsync(message, executor, token, history);
            } else {
                logger.Warn("PostReceiver", $"不支持的上报类型 {post.GetType().Name}");
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception ex) {
            logger.Error(ex, $"派发 {post.GetType().Name} 失败");
        }
    }
}
