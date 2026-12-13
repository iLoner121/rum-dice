using System.Collections.Concurrent;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MessageReceiver(RuntimeEnv env, EventManager eventManager, IRumLogger logger) : IDisposable {
    private readonly ConcurrentQueue<(AllType Type, Post Post)> _recvQueue = new();
    private readonly object _timerLock = new();
    private Timer? _recvTimer;
    private int _isProcessing;

    public void Enqueue(Post post, AllType type) {
        if (post is null) {
            logger.Error(new ArgumentNullException(nameof(post)), "加入收信队列失败");
            return;
        }
        _recvQueue.Enqueue((type, post));
    }

    public void Start() {
        lock (_timerLock)
            _recvTimer ??= new Timer(_ => ProcessPending(), null, 1000, env.Setting.UserConfig.RecvWakeDuration);
    }

    public void Stop() {
        lock (_timerLock) {
            _recvTimer?.Dispose();
            _recvTimer = null;
        }
    }

    public void Dispose() => Stop();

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

    private void Dispatch(AllType type, Post post) {
        // 保留触发次序，和原来一样不等待监听器完成。
        if (type is AllType.PrivateMsg or AllType.GroupMsg) {
            _ = eventManager.HandleEvent(type, post);
            _ = eventManager.HandleEvent(AllType.Msg, post);
            _ = eventManager.HandleEvent(AllType.Post, post);
            if (type == AllType.PrivateMsg)
                eventManager.HandlePrivateMessage(post);
            else
                eventManager.HandleGroupMessage(post);
        } else {
            _ = eventManager.HandleEvent(AllType.Post, post);
            _ = eventManager.HandleEvent(type, post);
        }
    }
}
