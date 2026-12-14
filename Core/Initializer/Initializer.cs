using Microsoft.Extensions.Hosting;
using RumDice.Framework;

namespace RumDice.Core;

public class Initializer(
    RuntimeEnv env,
    IEnumerable<ScanStats> scanStatsTable,
    ReturnWordStore returnWordStore,
    IEnumerable<IPlatformClient> platformClients,
    DataCenter dataCenter,
    MessageReceiver messageReceiver,
    MessageSender messageSender,
    IRumLogger logger,
    EventManager eventManager,
    IRumTimer rumTimer) : IHostedService {
    /// <summary>加载本地数据，完成模块初始化后再启动平台客户端。</summary>
    public async Task StartAsync(CancellationToken token) {
        var settings = env.Setting;
        logger.Info("Initializer", "启动开始");

        foreach (var scanStats in scanStatsTable)
            logger.Info("Initializer", $"模块扫描完成：{scanStats}");
        await dataCenter.ScanAll();
        var scanIssues = dataCenter.GetFileIssues();
        if (scanIssues.Count > 0)
            logger.Warn("Initializer", $"启动扫描发现 {scanIssues.Count} 个异常 JSON 文件，已跳过并在日志中记录详情");
        await returnWordStore.LoadAsync(Array.Empty<string>());

        messageReceiver.Start();
        ThreadPool.SetMinThreads(5, 5);
        int maxThreads = settings.UserConfig.MaxThreadCount + 10;
        ThreadPool.SetMaxThreads(maxThreads, maxThreads);

        // 等启动监听器完成后，定时任务才能使用初始化结果。
        await eventManager.HandleEvent(AllType.Start, cancellationToken: token);
        await rumTimer.StartTimer();

        logger.Info("Initializer", "初始化已完成，3秒后开始启动服务");
        await Task.Delay(TimeSpan.FromSeconds(3), token);

        var tasks = new List<Task>();
        foreach (var client in platformClients) {
            if (!client.IsEnabled)
                continue;
            logger.Info("Initializer", $"开始启动 {client.Platform} 客户端服务");
            tasks.Add(client.StartAsync(messageReceiver.Enqueue, token).AsTask());
        }
        await Task.WhenAll(tasks);
        // 启动事件可以入队，等平台启动后再发送。
        messageSender.Start();
    }

    /// <summary>停止收发队列的定时处理。</summary>
    public Task StopAsync(CancellationToken token) {
        messageReceiver.Stop();
        messageSender.Stop();
        logger.Info("Initializer", "服务已关闭");
        return Task.CompletedTask;
    }
}
