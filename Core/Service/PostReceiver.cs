using RumDice.Framework;

namespace RumDice.Core;

public sealed class PostReceiver(RuntimeEnv env, EventManager eventManager, MatchCenter matchCenter,
    ModuleExecutor executor, IRumLogger logger) : IDisposable {
    private readonly record struct Session(Platform Platform, string ConnectionId, Scope Scope);

    private readonly Lock _gate = new();
    private readonly Dictionary<Session, Queue<Post>> _queues = [];
    private readonly Queue<Session> _ready = new();
    private Timer? _timer;
    private CancellationTokenSource? _run;
    private Task _cancellation = Task.CompletedTask;
    private TaskCompletionSource? _idle;
    private int _active;
    private volatile bool _closed;

    public void Enqueue(Post post) {
        if (post is null) {
            logger.Error(new ArgumentNullException(nameof(post)), "加入收信队列失败");
            return;
        }
        var key = new Session(post.Connection.Platform, post.Connection.Id,
            post is Message message ? message.ScopeChain.Current : default);
        lock (_gate) {
            if (_closed)
                return;
            // 在途会话保留空队列，后续消息只能由完成路径重新排入就绪队列。
            if (!_queues.TryGetValue(key, out var queue)) {
                _queues.Add(key, queue = new Queue<Post>());
                _ready.Enqueue(key);
            }
            queue.Enqueue(post);
        }
    }

    public void Start() {
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_timer != null)
                return;
            var run = _run ??= new CancellationTokenSource();
            _timer = new Timer(_ => {
                lock (_gate) {
                    if (_run == run)
                        Schedule();
                }
            }, null, 1000, env.Setting.UserConfig.RecvWakeDuration);
        }
    }

    /// <summary>请求取消在途分发，保留尚未领取的上报。</summary>
    public void Stop() {
        lock (_gate) {
            _timer?.Dispose();
            _timer = null;
            if (_run == null)
                return;
            var run = _run;
            _run = null;
            _cancellation = Task.WhenAll(_cancellation, CancelAsync(run, _idle?.Task ?? Task.CompletedTask));
        }
    }

    private async Task CancelAsync(CancellationTokenSource run, Task idle) {
        using (run) {
            try {
                await run.CancelAsync();
            } catch (Exception ex) {
                logger.Error(ex, "收信取消回调失败");
            }
            await idle;
        }
    }

    public void Dispose() => _ = ShutdownAsync();

    internal Task ShutdownAsync() {
        lock (_gate) {
            if (!_closed) {
                _closed = true;
                Stop();
                int queued = _queues.Values.Sum(queue => queue.Count);
                _queues.Clear();
                _ready.Clear();
                logger.Info("PostReceiver", $"停止收信，未处理 {queued}");
            }
            return _cancellation;
        }
    }

    // 手动驱动一轮并等待空闲，供无定时器的管道测试使用。
    internal Task ProcessPendingAsync() {
        lock (_gate) {
            if (!_closed) {
                _run ??= new CancellationTokenSource();
                Schedule();
            }
            return _idle?.Task ?? Task.CompletedTask;
        }
    }

    // 仅持锁时调用。先占用名额，再把同步处理部分也移出回调线程。
    private void Schedule() {
        while (_run != null && _active < env.Setting.UserConfig.MaxThreadCount && _ready.TryDequeue(out var key)) {
            var post = _queues[key].Dequeue();
            var token = _run.Token;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _active++;
            _ = Task.Run(() => ProcessAsync(key, post, token));
        }
    }

    private async Task ProcessAsync(Session key, Post post, CancellationToken token) {
        try {
            token.ThrowIfCancellationRequested();
            await DispatchAsync(post, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // 正常停止。
        } finally {
            lock (_gate) {
                _active--;
                if (!_closed) {
                    if (_queues[key].Count == 0)
                        _queues.Remove(key);
                    else
                        _ready.Enqueue(key);
                    Schedule();
                }
                if (_active == 0) {
                    _idle!.TrySetResult();
                    _idle = null;
                }
            }
        }
    }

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
