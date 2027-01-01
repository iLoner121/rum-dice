using System.Collections.Concurrent;
using System.Collections.Frozen;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MessageSender(
    RuntimeEnv env,
    IEnumerable<IPlatformClient> platformClients,
    IRumLogger logger) : IMessageSender, IDisposable {
    private readonly FrozenDictionary<string, IPlatformClient> _clientTable = BuildClientTable(platformClients);
    private readonly ConcurrentQueue<Reply> _replyQueue = new();
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _stopping;
    private bool _inFlight;
    private Timer? _sendTimer;
    private CancellationTokenSource? _timerCancellation;
    private int _isSending;

    // 同一平台可有多个连接，连接名全局唯一且区分大小写。
    private static FrozenDictionary<string, IPlatformClient> BuildClientTable(IEnumerable<IPlatformClient> clients) {
        var table = new Dictionary<string, IPlatformClient>(StringComparer.Ordinal);
        foreach (var client in clients) {
            ArgumentException.ThrowIfNullOrWhiteSpace(client.ConnectionId);
            if (!table.TryAdd(client.ConnectionId, client))
                throw new InvalidOperationException($"连接 {client.ConnectionId} 重复注册");
        }
        return table.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>按原消息的来源生成文本回复并入队。</summary>
    public ValueTask SendMessageAsync(string text, Message source, CancellationToken cancellationToken = default) =>
        SendMessageAsync(new Reply(text).Bind(source), cancellationToken);

    public ValueTask SendMessageAsync(Reply reply, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(reply);
        lock (_gate) {
            ThrowIfStopped();
            _replyQueue.Enqueue(reply);
        }
        return ValueTask.CompletedTask;
    }

    // 整批验证通过后才入队，避免后面的无效回复导致部分发送。
    public ValueTask SendMessageAsync(IReadOnlyList<Reply> replyList, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(replyList);
        foreach (var reply in replyList)
            Validate(reply);

        lock (_gate) {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfStopped();
            foreach (var reply in replyList)
                _replyQueue.Enqueue(reply);
        }
        return ValueTask.CompletedTask;
    }

    private static void Validate(Reply reply) {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(reply.Target, nameof(Reply.Target));
        ArgumentNullException.ThrowIfNull(reply.Text, nameof(Reply.Text));
    }

    /// <summary>启动定时发送，按配置间隔检查队列。</summary>
    public void Start() {
        lock (_gate) {
            ThrowIfStopped();
            if (_sendTimer is not null)
                return;

            _timerCancellation = new CancellationTokenSource();
            var token = _timerCancellation.Token;
            _sendTimer = new Timer(state => _ = DrainFromTimerAsync(token), null, 1000, env.Setting.UserConfig.SendWakeDuration);
        }
    }

    /// <summary>停止定时发送，取消当前轮次的等待。</summary>
    public void Stop() {
        CancellationTokenSource? cancellation;
        lock (_gate) {
            _sendTimer?.Dispose();
            _sendTimer = null;
            cancellation = _timerCancellation;
            _timerCancellation = null;
        }
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private void ThrowIfStopped() {
        if (_shutdown.IsCancellationRequested)
            throw new OperationCanceledException("发信已停止");
    }

    internal Task ShutdownAsync() {
        lock (_gate) {
            if (_stopping != null)
                return _stopping;
            _sendTimer?.Dispose();
            _sendTimer = null;
            _timerCancellation?.Dispose();
            _timerCancellation = null;
            int queued = _replyQueue.Count;
            _replyQueue.Clear();
            _stopping = _shutdown.CancelAsync();
            logger.Info("MessageSender", $"停止发信，待发 {queued}，发送中结果未知 {(_inFlight ? 1 : 0)}");
            return _stopping;
        }
    }

    public void Dispose() {
        _ = ShutdownAsync();
        _shutdown.Dispose();
    }

    // 捕获后台发送异常，正常停机时忽略取消。
    private async Task DrainFromTimerAsync(CancellationToken token) {
        try {
            await DrainOnceAsync(cancellationToken: token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested || _shutdown.IsCancellationRequested) {
            // 定时器已停止。
        } catch (Exception ex) {
            logger.Error(ex, "处理发信队列失败");
        }
    }

    /// <summary>按队列顺序发送，上一轮尚未结束时跳过本轮，返回本轮实际处理项的发送结果。</summary>
    internal async ValueTask<IReadOnlyList<SendResult>> DrainOnceAsync(bool applyDelay = true, CancellationToken cancellationToken = default) {
        if (Interlocked.CompareExchange(ref _isSending, 1, 0) != 0)
            return [];

        var results = new List<SendResult>();
        try {
            CancellationToken shutdown;
            lock (_gate) {
                if (_stopping != null || _replyQueue.IsEmpty)
                    return results;
                shutdown = _shutdown.Token;
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown);
            cancellationToken = linked.Token;
            var config = env.Setting.UserConfig;
            while (!_replyQueue.IsEmpty) {
                if (applyDelay) {
                    int min = config.MinDuration;
                    int max = Math.Max(min, config.MaxDuration);
                    int delay = Random.Shared.Next(min, max + 1);
                    if (delay > 0)
                        await Task.Delay(delay, cancellationToken);
                }

                // 等待期间若停止，保留尚未交给平台的包。
                Reply? reply;
                lock (_gate) {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfStopped();
                    if (!_replyQueue.TryDequeue(out reply))
                        break;
                    _inFlight = true;
                }
                var target = reply.Target!;
                try {
                    if (!_clientTable.TryGetValue(target.ConnectionId, out var client) ||
                        client.Platform != target.Platform) {
                        var reason = $"连接 {target.ConnectionId} 未注册或平台不匹配";
                        logger.Warn("MessageSender", $"{reason}，跳过发送");
                        results.Add(SendResult.Rejected(reason));
                        continue;
                    }
                    if (!client.IsEnabled) {
                        var reason = $"连接 {target.ConnectionId} 未启用";
                        logger.Warn("MessageSender", $"{reason}，跳过发送");
                        results.Add(SendResult.Disconnected(reason));
                        continue;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    results.Add(await client.SendAsync(reply, cancellationToken));
                } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                } catch (Exception ex) {
                    logger.Error(ex, $"向连接 {target.ConnectionId} 发送失败");
                    results.Add(SendResult.Unknown(ex.GetType().Name));
                } finally {
                    lock (_gate)
                        _inFlight = false;
                }
            }
            return results;
        } finally {
            Volatile.Write(ref _isSending, 0);
        }
    }
}
