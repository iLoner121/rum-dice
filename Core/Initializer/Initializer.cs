using Microsoft.Extensions.Hosting;
using RumDice.Framework;

namespace RumDice.Core;

public class Initializer(
    RuntimeEnv env,
    IEnumerable<ScanStats> scanStatsTable,
    ReplyTextStore replyTextStore,
    IEnumerable<IPlatformClient> platformClients,
    DataCenter dataCenter,
    PostReceiver postReceiver,
    MessageSender messageSender,
    IRumLogger logger,
    EventManager eventManager,
    IRumTimer rumTimer,
    IHostApplicationLifetime lifetime) : IHostedService {
    private readonly PlatformSession[] _sessions = platformClients.OfType<PlatformSession>().Where(c => c.IsEnabled).ToArray();
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _stopping;
    private Task? _watch;
    private bool _started;
    internal bool AllPlatformsFailed { get; private set; }

    /// <summary>加载本地数据，完成模块初始化后再启动平台客户端。</summary>
    public async Task StartAsync(CancellationToken token) {
        lock (_gate) {
            if (_started || _stopping != null)
                throw new InvalidOperationException("宿主已经启动或停止");
            _started = true;
        }
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
        try {
            await InitializeAsync(startup.Token);
        } catch {
            await StopAsync(default);
            throw;
        }
    }

    private async Task InitializeAsync(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var settings = env.Setting;
        logger.Info("Initializer", "启动开始");

        foreach (var scanStats in scanStatsTable)
            logger.Info("Initializer", $"模块扫描完成：{scanStats}");
        await dataCenter.ScanAll();
        replyTextStore.Load();
        var scanIssues = dataCenter.GetFileIssues();
        if (scanIssues.Count > 0)
            logger.Warn("Initializer", $"启动扫描发现 {scanIssues.Count} 个异常 JSON 文件，已跳过并在日志中记录详情");

        postReceiver.Start();
        ThreadPool.SetMinThreads(5, 5);
        int maxThreads = settings.UserConfig.MaxThreadCount + 10;
        ThreadPool.SetMaxThreads(maxThreads, maxThreads);

        // 等启动监听器完成后，定时任务才能使用初始化结果。
        // 停机只中断宿主的等待，不把停机令牌传给启动监听器。
        await Task.Run(() => eventManager.HandleEvent(EventType.Start).AsTask(), token).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        await rumTimer.StartTimer();

        logger.Info("Initializer", "初始化已完成，3秒后开始启动服务");
        await Task.Delay(TimeSpan.FromSeconds(3), token);

        var tasks = new List<Task>();
        foreach (var client in platformClients) {
            if (!client.IsEnabled)
                continue;
            logger.Info("Initializer", $"开始启动 {client.Platform} 客户端服务");
            tasks.Add(client.StartAsync(postReceiver.Enqueue, token).AsTask());
        }
        await Task.WhenAll(tasks);
        // 启动监听器可主动发送，等平台启动后再发送。
        token.ThrowIfCancellationRequested();
        messageSender.Start();
        if (_sessions.Length > 0 && _sessions.Length == platformClients.Count(c => c.IsEnabled))
            _watch = WatchPlatformsAsync();
    }

    private async Task WatchPlatformsAsync() {
        try {
            await Task.WhenAll(_sessions.Select(s => s.Failure)).WaitAsync(_shutdown.Token);
            if (_shutdown.IsCancellationRequested || lifetime.ApplicationStopping.IsCancellationRequested)
                return;
            AllPlatformsFailed = true;
            lifetime.StopApplication();
        } catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) {
            // 主机正常关闭。
        }
    }

    // 不排空队列，不等待业务。截止时间只约束基础设施清理。
    public Task StopAsync(CancellationToken token) {
        lock (_gate)
            return _stopping ??= ShutdownAsync(token);
    }

    private async Task ShutdownAsync(CancellationToken token) {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var sending = messageSender.ShutdownAsync();
        postReceiver.Dispose();
        (rumTimer as IDisposable)?.Dispose();
        Task[] cleanup = [
            sending, _shutdown.CancelAsync(), _watch ?? Task.CompletedTask,
            .. _sessions.Select(client => client.StopAsync(default))
        ];
        var completed = Task.WhenAll(cleanup);
        try {
            await completed.WaitAsync(deadline.Token);
            logger.Info("Initializer", "服务已关闭");
        } catch (OperationCanceledException) when (deadline.IsCancellationRequested) {
            logger.Warn("Initializer", $"停止等待已结束，未完成清理 {cleanup.Count(t => !t.IsCompleted)}");
            _ = ObserveLateCleanupAsync(completed);
        }
    }

    private async Task ObserveLateCleanupAsync(Task cleanup) {
        try {
            await cleanup;
        } catch (Exception ex) {
            logger.Warn("Initializer", $"延迟清理异常 {ex.GetType().Name}");
        }
    }
}
