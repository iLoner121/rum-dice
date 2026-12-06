using Microsoft.Extensions.Hosting;
using RumDice.Framework;

namespace RumDice.Core;

public class Initializer(
    ICoreData globalData,
    IServiceManager serviceManager,
    QQClientConnector qqConnector,
    KookClientConnector kookConnector,
    DataCenter dataCenter,
    IMsgPipeline messagePipeline,
    IRumLogger logger,
    IEventManager eventManager,
    IRumTimer rumTimer) : IHostedService
{
    public async Task StartAsync(CancellationToken token)
    {
        var settings = globalData.Setting;
        logger.Initialize(settings, globalData.RootDic);
        logger.Info("Initializer", "启动开始");

        await globalData.Initialize();
        await serviceManager.Initialize();
        dataCenter.Initialize(settings, globalData.RootDic);
        await dataCenter.ScanAll();
        var scanIssues = dataCenter.GetFileIssues();
        if (scanIssues.Count > 0)
            logger.Warn("Initializer", $"启动扫描发现 {scanIssues.Count} 个异常 JSON 文件，已跳过并在日志中记录详情");
        await globalData.LoadReturnWord();

        await messagePipeline.Initialize(0);
        ThreadPool.SetMinThreads(5, 5);
        int maxThreads = settings.UserConfig.MaxThreadCount + 10;
        ThreadPool.SetMaxThreads(maxThreads, maxThreads);

        await eventManager.HandleEvent(AllType.Start, new Post());
        await rumTimer.StartTimer();

        logger.Info("Initializer", "初始化已完成，3秒后开始启动服务");
        await Task.Delay(TimeSpan.FromSeconds(3), token);

        var server = settings.ServerConfig;
        var tasks = new List<Task>();
        if (server.QQbot)
        {
            logger.Info("Initializer", "开始启动QQ客户端服务");
            var endpoint = new UriBuilder("ws", server.Location, server.Port).Uri;
            tasks.Add(qqConnector.StartServerAsync(endpoint.AbsoluteUri).AsTask());
        }
        if (server.KOOKbot)
        {
            logger.Info("Initializer", "开始启动Kook客户端服务");
            tasks.Add(kookConnector.RunServerAsync(server.KookToken).AsTask());
        }
        await Task.WhenAll(tasks);
    }

    public Task StopAsync(CancellationToken token)
    {
        logger.Info("Initializer", "服务已关闭");
        return Task.CompletedTask;
    }
}
