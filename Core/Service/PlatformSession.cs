using System.Collections.Frozen;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>只管理宿主与单个 SDK 实例的生命周期。断线恢复完全由 SDK 驱动。</summary>
internal abstract class PlatformSession(RuntimeEnv env, IRumLogger logger,
    Func<Exception?, (bool Fatal, string Description)> classifyError) : IPlatformClient {
    protected static readonly FrozenSet<string> Placeholders =
        new[] { "111", "xxx", "token", "your_token", "your-token", "replace-me" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly HashSet<(Target, string, string, string?)> _seen = [];
    private readonly Queue<((Target, string, string, string?) Key, long Time)> _recent = new();
    protected CancellationToken Shutdown { get; private set; }
    private Action<Post>? _receive;
    private Task? _startup;
    private Task? _stopping;
    private string? _account;
    private bool _online;

    protected ServerConfig Settings => env.Setting.ServerConfig;
    protected IRumLogger Logger => logger;
    public abstract Platform Platform { get; }
    public string ConnectionId => Platform.ToConnectionKey();
    public abstract bool IsEnabled { get; }
    internal Task FirstReady => _ready.Task;
    internal Task Failure => _failed.Task;
    internal TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(10);
    protected int RequestTimeoutMs => (int)Math.Clamp(Math.Ceiling(SendTimeout.TotalMilliseconds), 50, int.MaxValue);
    protected abstract Task ConnectAsync(CancellationToken token);
    protected abstract Task CloseAsync();
    protected abstract Task<SendResult> SendCoreAsync(Reply reply, string account, Action markDispatching, CancellationToken token);
    protected virtual SendResult ClassifySendException(Exception error, bool dispatched) =>
        ClassifyCommonSendException(error.GetBaseException(), dispatched);

    public ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) {
            if (_startup != null || _shutdown.IsCancellationRequested)
                throw new InvalidOperationException("平台已启动或关闭");
            Shutdown = _shutdown.Token;
            _receive = onReceived;
            _startup = StartClientAsync(cancellationToken);
        }
        return ValueTask.CompletedTask;
    }

    private async Task StartClientAsync(CancellationToken startupToken) {
        await Task.Yield();
        using var registration = startupToken.Register(() => _ = StopAsync(default));
        try {
            Shutdown.ThrowIfCancellationRequested();
            Logger.Info(ConnectionId, "Starting");
            await ConnectAsync(Shutdown);
        } catch (Exception ex) when (!_shutdown.IsCancellationRequested) {
            Fail(classifyError(ex).Description);
        } catch (Exception) when (_shutdown.IsCancellationRequested) { }
    }

    protected void Fail(string reason) {
        lock (_gate) {
            if (_shutdown.IsCancellationRequested || !_failed.TrySetResult()) return;
            _online = false;
            Logger.Warn(ConnectionId, $"Faulted {reason}");
        }
    }

    protected Task Online(ulong? id, bool ready) {
        lock (_gate) {
            if (_shutdown.IsCancellationRequested || _failed.Task.IsCompleted || id is null or 0)
                return Task.CompletedTask;
            var account = id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_account != null && _account != account) {
                Fail("机器人身份发生变化");
                return Task.CompletedTask;
            }
            if (_online || (!ready && _account == null)) return Task.CompletedTask;
            _account = account;
            _online = true;
            _ready.TrySetResult();
            Logger.Info(ConnectionId, "Online");
        }
        return Task.CompletedTask;
    }

    protected Task Disconnected(Exception? error) {
        lock (_gate) {
            _online = false;
            if (_shutdown.IsCancellationRequested) return Task.CompletedTask;
            var (fatal, description) = classifyError(error);
            if (fatal)
                Fail(description);
            else
                Logger.Warn(ConnectionId, $"Recovering {description}");
        }
        return Task.CompletedTask;
    }

    protected void Publish(Message message, TimeSpan window, string? index = null) {
        lock (_gate) {
            if (!_online || _account != message.Connection.AccountId || _shutdown.IsCancellationRequested) return;
            // 单个连接使用固定去重窗口，按插入顺序淘汰，避免满表扫描。
            long now = Environment.TickCount64;
            while (_recent.TryPeek(out var oldest) && now - oldest.Time >= window.TotalMilliseconds)
                _seen.Remove(_recent.Dequeue().Key);
            var key = (message.Target, _account, message.Id, index);
            if (_seen.Contains(key)) return;
            if (_seen.Count >= 10000) {
                Logger.Warn(ConnectionId, "消息去重表已满，拒绝新消息");
                return;
            }
            _seen.Add(key);
            _recent.Enqueue((key, now));
            _receive!(message);
        }
    }

    public async ValueTask<SendResult> SendAsync(Reply reply, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(reply);
        cancellationToken.ThrowIfCancellationRequested();
        if (reply.Target is null || reply.Target.Platform != Platform || reply.Target.ConnectionId != ConnectionId)
            return WarnAndReturn(SendResult.Rejected("无效的回复目标"));
        if (string.IsNullOrWhiteSpace(reply.Text))
            return WarnAndReturn(SendResult.Rejected("回复文本为空"));

        string account;
        lock (_gate) {
            if (!_online || _account == null || _shutdown.IsCancellationRequested)
                return WarnAndReturn(SendResult.Disconnected("平台未就绪"));
            account = _account;
        }
        if (reply.Link is { } origin && (origin.AccountId != account || origin.Target != reply.Target))
            return WarnAndReturn(SendResult.Rejected("回复来源与当前连接或目标不匹配"));

        bool dispatched = false;
        void MarkDispatching() => Volatile.Write(ref dispatched, true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Shutdown);
        deadline.CancelAfter(SendTimeout);
        try {
            var result = await SendCoreAsync(reply, account, MarkDispatching, deadline.Token).WaitAsync(deadline.Token);
            return result.Status == SendStatusType.Sent ? result : WarnAndReturn(result);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            if (Volatile.Read(ref dispatched))
                Logger.Warn(ConnectionId, "发送失败 [Unknown] 发送中取消，结果未知");
            throw new OperationCanceledException(cancellationToken);
        } catch (Exception ex) {
            bool isDispatched = Volatile.Read(ref dispatched);
            SendResult failure = ex switch {
                SendRejectedException rejected => SendResult.Rejected(rejected.Message),
                SendRateLimitedException throttled => SendResult.RateLimited(throttled.Message, throttled.RetryAfter),
                OperationCanceledException when _shutdown.IsCancellationRequested => isDispatched
                    ? SendResult.Unknown("平台关闭，发送结果未知")
                    : SendResult.Disconnected("平台已关闭"),
                _ => ClassifySendException(ex, isDispatched)
            };
            return WarnAndReturn(failure);
        }
    }

    private SendResult WarnAndReturn(SendResult result) {
        var suffix = result.RetryAfter is { } wait ? $" retry_after={wait.TotalSeconds:0.###}s" : string.Empty;
        Logger.Warn(ConnectionId, $"发送失败 [{result.Status}] {result.Reason}{suffix}");
        return result;
    }

    // 仅用于连接器自己的固定拒绝或限流原因，不得携带请求值或 SDK 异常文本。
    protected sealed class SendRejectedException(string reason) : Exception(reason);

    protected sealed class SendRateLimitedException(string reason, TimeSpan? retryAfter = null) : Exception(reason) {
        public TimeSpan? RetryAfter { get; } = retryAfter;
    }

    protected static SendResult ClassifyCommonSendException(Exception? cause, bool dispatched) => cause switch {
        OperationCanceledException or TimeoutException => dispatched
            ? SendResult.Unknown("发送超时，结果未知")
            : SendResult.TransientFailure("发信前请求超时"),
        HttpRequestException or IOException or System.Net.Sockets.SocketException => dispatched
            ? SendResult.Unknown($"{cause.GetType().Name}，结果未知")
            : SendResult.TransientFailure(cause.GetType().Name),
        _ => dispatched
            ? SendResult.Unknown($"{cause?.GetType().Name ?? "Exception"}，结果未知")
            : SendResult.TransientFailure(cause?.GetType().Name ?? "Exception")
    };

    protected static string DescribeCommon(Exception? error) => error switch {
        OperationCanceledException or TimeoutException => "超时或取消，结果未知",
        _ => error?.GetType().Name ?? "Disconnected"
    };

    // 调用者取消的只是等待。即使启动稍后才返回，也由同一任务完成关闭。
    internal Task StopAsync(CancellationToken token) {
        Task stopping;
        lock (_gate) {
            if (_stopping == null) {
                _online = false;
                _receive = null;
                _seen.Clear();
                _recent.Clear();
                _stopping = ShutdownAsync(_shutdown.CancelAsync());
            }
            stopping = _stopping;
        }
        return stopping.WaitAsync(token);
    }

    private async Task ShutdownAsync(Task cancellation) {
        await Task.Yield();
        try {
            await cancellation;
        } catch (Exception ex) {
            Logger.Warn(ConnectionId, $"取消平台请求失败 {classifyError(ex).Description}");
        }
        try {
            if (_startup != null)
                await _startup;
        } catch (Exception ex) {
            Logger.Warn(ConnectionId, $"平台启动任务退出异常 {classifyError(ex).Description}");
        }
        try {
            await CloseAsync();
            Logger.Info(ConnectionId, "Stopped");
        } catch (Exception ex) {
            Logger.Warn(ConnectionId, $"停止平台时发生异常 {classifyError(ex).Description}");
        } finally {
            _shutdown.Dispose();
        }
    }
}
