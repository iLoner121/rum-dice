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

    // 按平台建立发送路由，拒绝同一平台的重复注册。
    private static FrozenDictionary<BotType, IPlatformClient> BuildClientTable(IEnumerable<IPlatformClient> clients) {
        var table = new Dictionary<BotType, IPlatformClient>();
        foreach (var client in clients) {
            if (!table.TryAdd(client.Platform, client))
                throw new InvalidOperationException($"平台 {client.Platform} 重复注册");
        }
        return table.ToFrozenDictionary();
    }

    /// <summary>按原消息的来源生成文本回复并入队。</summary>
    public ValueTask SendMessageAsync(string message, Post sourcePost, CancellationToken cancellationToken = default) {
        if (sourcePost is not BaseMsg) {
            cancellationToken.ThrowIfCancellationRequested();
            logger.Error(new ArgumentException("回复来源必须是消息", nameof(sourcePost)), "无法生成回信包");
            return ValueTask.CompletedTask;
        }
        return SendMessageAsync(MsgHelper.MakeSend(message, sourcePost), cancellationToken);
    }

    /// <summary>展开并拆分消息，完成入队后返回。</summary>
    public async ValueTask SendMessageAsync(Send send, CancellationToken cancellationToken = default) {
        var segments = send is null ? null : await processor.ProcessAsync(send, cancellationToken);
        Enqueue(segments, cancellationToken);
    }

    /// <summary>等整批消息处理完毕后再按序入队。</summary>
    public async ValueTask SendMessageAsync(IReadOnlyList<Send> sends, CancellationToken cancellationToken = default) {
        var segments = sends is { Count: > 0 } ? await processor.ProcessAsync(sends, cancellationToken) : null;
        Enqueue(segments, cancellationToken);
    }

    /// <summary>平台操作直接入队，跳过模板展开和分段。</summary>
    public ValueTask SendOperationAsync(Send operation, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (operation is not null)
            _sendQueue.Enqueue(operation);
        return ValueTask.CompletedTask;
    }

    /// <summary>按原顺序将一批平台操作直接入队。</summary>
    public ValueTask SendOperationAsync(IReadOnlyList<Send> operations, CancellationToken cancellationToken = default) {
        Enqueue(operations, cancellationToken);
        return ValueTask.CompletedTask;
    }

    private void Enqueue(IReadOnlyList<Send>? sends, CancellationToken token) {
        // 整批提交前检查一次，避免取消导致只入队部分分段。
        token.ThrowIfCancellationRequested();
        if (sends is null)
            return;
        foreach (var send in sends) {
            if (send is not null)
                _sendQueue.Enqueue(send);
        }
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
