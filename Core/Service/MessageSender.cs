using System.Collections.Concurrent;
using System.Collections.Frozen;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MessageSender(
    RuntimeEnv env,
    MessageProcessor processor,
    IEnumerable<IPlatformClient> platformClients,
    IRumLogger logger) : IMessageSender, IDisposable {
    private readonly FrozenDictionary<BotType, IPlatformClient> _clientTable = BuildClientTable(platformClients);
    private readonly ConcurrentQueue<Send> _sendQueue = new();
    private readonly object _timerLock = new();
    private Timer? _sendTimer;
    private CancellationTokenSource? _timerCancellation;
    private int _isSending;

    private static FrozenDictionary<BotType, IPlatformClient> BuildClientTable(IEnumerable<IPlatformClient> clients) {
        var table = new Dictionary<BotType, IPlatformClient>();
        foreach (var client in clients) {
            if (!table.TryAdd(client.Platform, client))
                throw new InvalidOperationException($"平台 {client.Platform} 重复注册");
        }
        return table.ToFrozenDictionary();
    }

    public ValueTask SendMessageAsync(string message, Post sourcePost, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourcePost is not BaseMsg) {
            logger.Error(new ArgumentException("回复来源必须是消息", nameof(sourcePost)), "无法生成回信包");
            return ValueTask.CompletedTask;
        }
        return SendMessageAsync(MsgHelper.MakeSend(message, sourcePost), cancellationToken);
    }

    public ValueTask SendMessageAsync(Send send, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (send is not null)
            Enqueue(processor.Process(send));
        return ValueTask.CompletedTask;
    }

    public ValueTask SendMessageAsync(IReadOnlyList<Send> sends, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (sends is { Count: > 0 })
            Enqueue(processor.Process(sends));
        return ValueTask.CompletedTask;
    }

    public ValueTask SendOperationAsync(Send operation, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (operation is not null)
            _sendQueue.Enqueue(operation);
        return ValueTask.CompletedTask;
    }

    public ValueTask SendOperationAsync(IReadOnlyList<Send> operations, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (operations is not null)
            Enqueue(operations);
        return ValueTask.CompletedTask;
    }

    private void Enqueue(IReadOnlyList<Send> sends) {
        foreach (var send in sends) {
            if (send is not null)
                _sendQueue.Enqueue(send);
        }
    }

    public void Start() {
        lock (_timerLock) {
            if (_sendTimer is not null)
                return;

            _timerCancellation = new CancellationTokenSource();
            var token = _timerCancellation.Token;
            _sendTimer = new Timer(state => _ = DrainFromTimerAsync(token), null, 1000, env.Setting.UserConfig.SendWakeDuration);
        }
    }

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

    private async Task DrainFromTimerAsync(CancellationToken token) {
        try {
            await DrainOnceAsync(cancellationToken: token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // 定时器已停止。
        } catch (Exception ex) {
            logger.Error(ex, "处理发信队列失败");
        }
    }

    internal async ValueTask DrainOnceAsync(bool applyDelay = true, CancellationToken cancellationToken = default) {
        if (Interlocked.CompareExchange(ref _isSending, 1, 0) != 0)
            return;

        try {
            var config = env.Setting.UserConfig;
            while (!_sendQueue.IsEmpty) {
                if (applyDelay) {
                    int min = config.MinDuration;
                    int max = Math.Max(min, config.MaxDuration);
                    int delay = Random.Shared.Next(min, max + 1);
                    if (delay > 0)
                        await Task.Delay(delay, cancellationToken);
                }

                // 等待期间若停止，保留尚未交给平台的包。
                cancellationToken.ThrowIfCancellationRequested();
                if (!_sendQueue.TryDequeue(out var send))
                    break;
                try {
                    if (!_clientTable.TryGetValue(send.BotType, out var client) || !client.IsEnabled) {
                        logger.Warn("MessageSender", $"平台 {send.BotType} 未注册或未启用，跳过发送");
                        continue;
                    }
                    await client.SendAsync(send, cancellationToken);
                } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                } catch (Exception ex) {
                    logger.Error(ex, $"向平台 {send.BotType} 发送失败");
                }
            }
        } finally {
            Volatile.Write(ref _isSending, 0);
        }
    }
}
