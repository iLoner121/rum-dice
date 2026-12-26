using System.Collections.Concurrent;
using System.Collections.Frozen;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MessageSender(
    RuntimeEnv env,
    MessageProcessor processor,
    IEnumerable<IPlatformClient> platformClients,
    IRumLogger logger) : IMessageSender, IDisposable {
    private readonly FrozenDictionary<string, IPlatformClient> _clientTable = BuildClientTable(platformClients);
    private readonly ConcurrentQueue<Reply> _replyQueue = new();
    private readonly object _timerLock = new();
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
        SendMessageAsync(new Reply { Text = text, Target = source.Target }, cancellationToken);

    public async ValueTask SendMessageAsync(Reply reply, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(reply.Target, nameof(Reply.Target));
        ArgumentNullException.ThrowIfNull(reply.Text, nameof(Reply.Text));
        Enqueue(await processor.ProcessAsync(reply, cancellationToken), cancellationToken);
    }

    // 先检查整批目标，避免错误的主动发送引发模板执行或部分入队。
    public async ValueTask SendMessageAsync(IReadOnlyList<Reply> replyList, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(replyList);
        foreach (var reply in replyList) {
            ArgumentNullException.ThrowIfNull(reply);
            ArgumentNullException.ThrowIfNull(reply.Target, nameof(Reply.Target));
            ArgumentNullException.ThrowIfNull(reply.Text, nameof(Reply.Text));
        }
        Enqueue(await processor.ProcessAsync(replyList, cancellationToken), cancellationToken);
    }

    private void Enqueue(List<Reply> segments, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        foreach (var segment in segments)
            _replyQueue.Enqueue(segment);
    }

    /// <summary>启动定时发送，按配置间隔检查队列。</summary>
    public void Start() {
        lock (_timerLock) {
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
        lock (_timerLock) {
            _sendTimer?.Dispose();
            _sendTimer = null;
            cancellation = _timerCancellation;
            _timerCancellation = null;
        }
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    public void Dispose() => Stop();

    // 捕获后台发送异常，正常停机时忽略取消。
    private async Task DrainFromTimerAsync(CancellationToken token) {
        try {
            await DrainOnceAsync(cancellationToken: token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // 定时器已停止。
        } catch (Exception ex) {
            logger.Error(ex, "处理发信队列失败");
        }
    }

    /// <summary>按队列顺序发送，上一轮尚未结束时跳过本轮。</summary>
    internal async ValueTask DrainOnceAsync(bool applyDelay = true, CancellationToken cancellationToken = default) {
        if (Interlocked.CompareExchange(ref _isSending, 1, 0) != 0)
            return;

        try {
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
                cancellationToken.ThrowIfCancellationRequested();
                if (!_replyQueue.TryDequeue(out var reply))
                    break;
                var target = reply.Target!;
                try {
                    if (!_clientTable.TryGetValue(target.ConnectionId, out var client) ||
                        client.Platform != target.Platform || !client.IsEnabled) {
                        logger.Warn("MessageSender", $"连接 {target.ConnectionId} 未注册、平台不匹配或未启用，跳过发送");
                        continue;
                    }
                    await client.SendAsync(reply, cancellationToken);
                } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                } catch (Exception ex) {
                    logger.Error(ex, $"向连接 {target.ConnectionId} 发送失败");
                }
            }
        } finally {
            Volatile.Write(ref _isSending, 0);
        }
    }
}
