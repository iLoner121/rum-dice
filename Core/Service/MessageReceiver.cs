using System.Collections.Concurrent;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MessageReceiver(RuntimeEnv env, EventManager eventManager, IRumLogger logger) : IDisposable {
    private readonly ConcurrentQueue<(AllType Type, Post Post)> _recvQueue = new();
    private readonly object _timerLock = new();
    private Timer? _recvTimer;
    private int _isProcessing;

    /// <summary>将平台事件和原始参数一起放入收信队列。</summary>
    public void Enqueue(Post post, AllType type) {
        if (post is null) {
            logger.Error(new ArgumentNullException(nameof(post)), "加入收信队列失败");
            return;
        }
        _recvQueue.Enqueue((type, post));
    }

    /// <summary>启动定时收信，重复调用不会创建新定时器。</summary>
    public void Start() {
        lock (_timerLock)
            _recvTimer ??= new Timer(_ => ProcessPending(), null, 1000, env.Setting.UserConfig.RecvWakeDuration);
    }

    /// <summary>停止定时收信，保留队列中尚未处理的事件。</summary>
    public void Stop() {
        lock (_timerLock) {
            _recvTimer?.Dispose();
            _recvTimer = null;
        }
    }

    public void Dispose() => Stop();

    /// <summary>按入队顺序派发事件，避免多个定时回调同时取信。</summary>
    internal void ProcessPending() {
        if (Interlocked.CompareExchange(ref _isProcessing, 1, 0) != 0)
            return;

        try {
            while (_recvQueue.TryDequeue(out var item)) {
                if (ThreadPool.ThreadCount > env.Setting.UserConfig.MaxThreadCount)
                    Thread.Sleep(100);

                try {
                    Dispatch(item.Type, item.Post);
                } catch (Exception ex) {
                    logger.Error(ex, $"派发事件 {item.Type} 失败");
                }
            }
        } finally {
            Volatile.Write(ref _isProcessing, 0);
        }
    }

    // 按约定顺序触发各类事件，不等待异步监听器完成。
    private void Dispatch(AllType type, Post post) {
        if (type is AllType.PrivateMsg or AllType.GroupMsg) {
            // 先触发具体消息事件，再触发通用事件，最后匹配消息规则。
            _ = eventManager.HandleEvent(type, post);
            _ = eventManager.HandleEvent(AllType.Msg, post);
            _ = eventManager.HandleEvent(AllType.Post, post);
            if (type == AllType.PrivateMsg)
                _ = eventManager.HandlePrivateMessage(post);
            else
                _ = eventManager.HandleGroupMessage(post);
        } else {
            _ = eventManager.HandleEvent(AllType.Post, post);
            _ = eventManager.HandleEvent(type, post);
        }
    }
}
