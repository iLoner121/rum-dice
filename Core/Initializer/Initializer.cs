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
    internal bool AllPlatformsFailed { get; private set; }

    /// <summary>加载本地数据，完成模块初始化后再启动平台客户端。</summary>
    public async Task StartAsync(CancellationToken token) {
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
        await eventManager.HandleEvent(EventType.Start, cancellationToken: token);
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
        messageSender.Start();
        if (_sessions.Length > 0 && _sessions.Length == platformClients.Count(c => c.IsEnabled))
            _ = WatchPlatformsAsync();
    }

    private async Task WatchPlatformsAsync() {
        try {
            await Task.WhenAll(_sessions.Select(s => s.Failure)).WaitAsync(lifetime.ApplicationStopping);
            AllPlatformsFailed = true;
            lifetime.StopApplication();
        } catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) {
            // 主机正常关闭。
        }
    }

    /// <summary>停止收发队列的定时处理。</summary>
    public async Task StopAsync(CancellationToken token) {
        var stopping = _sessions.Select(client => client.StopAsync(token)).ToArray();
        postReceiver.Stop();
        messageSender.Stop();
        await Task.WhenAll(stopping);
        logger.Info("Initializer", "服务已关闭");
    }
}
