using System.Collections.Frozen;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>只管理宿主与单个 SDK 实例的生命周期。断线恢复完全由 SDK 驱动。</summary>
internal abstract class PlatformSession(RuntimeEnv env, IRumLogger logger) : IPlatformClient {
    protected static readonly FrozenSet<string> Placeholders =
        new[] { "111", "xxx", "token", "your_token", "your-token", "replace-me" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly HashSet<(Target, string, string, string?)> _seen = [];
    private readonly Queue<((Target, string, string, string?) Key, long Time)> _recent = new();
    protected CancellationToken Shutdown => _shutdown.Token;
    private Action<Post>? _receive;
    private Task? _startup;
    private string? _account;
    private bool _online;

    protected ServerConfig Settings => env.Setting.ServerConfig;
    protected IRumLogger Logger => logger;
    public abstract Platform Platform { get; }
    public string ConnectionId => Platform.ToConnectionKey();
    public abstract bool IsEnabled { get; }
    internal Task FirstReady => _ready.Task;
    internal Task Failure => _failed.Task;
    protected abstract Task ConnectAsync(CancellationToken token);
    protected abstract Task CloseAsync();
    protected abstract Task SendCoreAsync(Reply reply, string account, CancellationToken token);

    public ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) {
            if (_startup != null || _shutdown.IsCancellationRequested)
                throw new InvalidOperationException("平台已启动或关闭");
            _receive = onReceived;
            _startup = StartClientAsync();
        }
        return ValueTask.CompletedTask;
    }

    private async Task StartClientAsync() {
        await Task.Yield();
        try {
            _shutdown.Token.ThrowIfCancellationRequested();
            Logger.Info(ConnectionId, "Starting");
            await ConnectAsync(_shutdown.Token);
        } catch (Exception ex) when (!_shutdown.IsCancellationRequested) {
            Fail(Describe(ex));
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
            var cause = error?.GetBaseException();
            if (cause is QQBot.Net.WebSocketClosedException { CloseCode: 4006 or 4014 }
                or QQBot.Net.HttpException { HttpCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                or Kook.Net.HttpException { HttpCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                || error?.Message is "Processing SelfUser failed" or "Processing Guilds failed")
                Fail(Describe(cause));
            else
                Logger.Warn(ConnectionId, $"Recovering {Describe(cause)}");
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

    public async ValueTask SendAsync(Reply reply, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        string account;
        lock (_gate) {
            if (!_online || _account == null || _shutdown.IsCancellationRequested)
                throw new InvalidOperationException("平台未就绪");
            account = _account;
        }
        if (reply.Target?.Platform != Platform || reply.Target.ConnectionId != ConnectionId || reply.Text == null ||
            (reply.Link is { } origin && (origin.AccountId != account || origin.Target != reply.Target)))
            throw new ArgumentException("无效的回复目标或内容");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try {
            await SendCoreAsync(reply, account, deadline.Token).WaitAsync(deadline.Token);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw new OperationCanceledException(cancellationToken);
        } catch (Exception ex) {
            Logger.Warn(ConnectionId, $"发送失败 {Describe(ex)}");
            // SDK 异常可能包含请求体、令牌和消息全文，不传递原异常。
            throw new InvalidOperationException($"平台发信失败 {Describe(ex)}");
        }
    }

    protected static string Describe(Exception? error) => error switch {
        QQBot.Net.WebSocketClosedException socket => $"QQ WebSocket {socket.CloseCode}",
        Kook.Net.WebSocketClosedException socket => $"KOOK WebSocket {socket.CloseCode}",
        QQBot.Net.HttpException qq => $"HTTP {(int)qq.HttpCode} QQ {qq.ErrorCode} {qq.QQBotCode}",
        Kook.Net.HttpException kook => $"HTTP {(int)kook.HttpCode} KOOK {kook.KookCode}",
        OperationCanceledException or TimeoutException => "超时或取消，结果未知",
        _ => error?.GetType().Name ?? "Disconnected"
    };

    internal async Task StopAsync(CancellationToken token) {
        lock (_gate) {
            if (_shutdown.IsCancellationRequested) return;
            _online = false;
            _receive = null;
            _seen.Clear();
            _recent.Clear();
        }
        await _shutdown.CancelAsync();
        try {
            if (_startup != null) await _startup.WaitAsync(token);
            await CloseAsync().WaitAsync(token);
            Logger.Info(ConnectionId, "Stopped");
        } catch (Exception ex) {
            Logger.Warn(ConnectionId, $"停止平台时发生异常 {Describe(ex)}");
        }
    }
}
