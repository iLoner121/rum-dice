using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using RumDice.Framework;

namespace RumDice.Core.Startup;

public class Startup {
    private const string Usage =
        "Usage: RumDice run|check|probe [--config <absolute-file> | --instance-dir <absolute-directory>]\n" +
        "       RumDice --help | --version\n" +
        "QQ: QQAppId + QQAppSecretEnv (environment variable name). KOOK: KookTokenEnv. Both use outbound WebSocket.";

    static Task<int> Main(string[] args) =>
        ExecuteAsync(args, AppContext.BaseDirectory, Console.Out, Console.Error);

    internal static async Task<int> ExecuteAsync(string[] args, string applicationDirectory,
        TextWriter output, TextWriter error, Func<LaunchConfiguration, Task>? runHost = null) {
        if (args is ["--version"]) {
            var assembly = typeof(Startup).Assembly;
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version!.ToString();
            output.WriteLine(version.Split('+', 2)[0]);
            return 0;
        }

        if (args is ["--help"] or ["-h"] || args.Length == 0) {
            output.WriteLine(Usage);
            return 0;
        }

        if (!TryGetConfigPath(args, applicationDirectory, out var configPath)) {
            error.WriteLine("Invalid mode or config option. Specify one fully qualified path.");
            error.WriteLine(Usage);
            return 2;
        }

        string mode = args[0];
        LaunchConfiguration config;
        try {
            config = LaunchConfiguration.Load(configPath, mode != "check");
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) {
            string details = ex switch {
                InvalidDataException invalid => invalid.Message,
                JsonReaderException reader => $"Invalid JSON at line {reader.LineNumber}, column {reader.LinePosition}.",
                JsonException => "Invalid value in the configuration. Check field types and ranges.",
                FileNotFoundException or DirectoryNotFoundException => "Configuration file not found.",
                UnauthorizedAccessException => "Configuration file is not readable.",
                _ => "Unable to read the configuration file."
            };
            error.WriteLine($"{mode}: {configPath}: {details}");
            return 1;
        }

        if (config.LegacyGateway)
            error.WriteLine("QQ now uses QQAppId and QQAppSecretEnv. Legacy Location/Port are ignored.");
        if (mode == "check") {
            output.WriteLine($"Configuration OK: {config.ConfigPath}");
            return 0;
        }

        try {
            if (mode == "probe") {
                using var probe = BuildHost(config, applicationDirectory);
                var sessions = probe.Services.GetServices<IPlatformClient>().OfType<PlatformSession>().Where(s => s.IsEnabled);
                return await ProbeAsync(sessions, output);
            }
            if (runHost is null) {
                // RunAsync owns disposal, including console lifetime registrations.
                var host = BuildHost(config, applicationDirectory);
                var initializer = host.Services.GetServices<IHostedService>().OfType<Initializer>().Single();
                await RunUntilStoppedAsync(host);
                if (initializer.AllPlatformsFailed) {
                    error.WriteLine("All enabled platforms failed. Check platform diagnostics.");
                    return 1;
                }
            } else
                await runHost(config);
            return 0;
        } catch (Exception) {
            error.WriteLine($"{mode}: {config.ConfigPath}: Host startup failed. Check the configured directories, platform endpoints and credentials.");
            return 1;
        }
    }

    internal static async Task RunUntilStoppedAsync(IHost host) {
        var stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        try {
            await host.RunAsync();
        } catch (OperationCanceledException) when (stopping.IsCancellationRequested) {
            // 启动尚未完成时收到退出信号，宿主会从 StartAsync 传播取消。
        }
    }

    // 仅检查 SDK 就绪，不启动业务模块、定时器、自动回复或发送队列。
    internal static async Task<int> ProbeAsync(IEnumerable<PlatformSession> sessions, TextWriter output) {
        var checks = sessions.Select(async session => {
            string result;
            try {
                await session.StartAsync(_ => { });
                var completed = await Task.WhenAny(session.FirstReady, session.Failure).WaitAsync(TimeSpan.FromSeconds(45));
                result = completed == session.FirstReady ? "ready" : "failed";
            } catch (TimeoutException) {
                result = "timeout";
            } finally {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try {
                    await session.StopAsync(stop.Token);
                } catch (OperationCanceledException) when (stop.IsCancellationRequested) {
                    result = "timeout";
                }
            }
            return (session.ConnectionId, result);
        });
        var results = await Task.WhenAll(checks);
        foreach (var (name, result) in results)
            output.WriteLine($"{name} {result}");
        return results.Length > 0 && results.All(r => r.result == "ready") ? 0 : 1;
    }

    internal static IHost BuildHost(LaunchConfiguration config, string applicationDirectory,
        Action<IServiceCollection>? configure = null) {
        var host = new HostBuilder()
            .UseContentRoot(applicationDirectory)
            .UseConsoleLifetime()
            .UseDefaultServiceProvider(options => options.ValidateScopes = true)
            .ConfigureLogging(logging => logging.ClearProviders())
            .ConfigureServices(services => {
                services.AddSingleton(config.Env);
                services.AddSingleton<IRumLogger, RumLogger>();
                services.AddSingleton<DataCenter>();
                services.AddSingleton(new ReplyNaming("RumDice.Module"));
                services.AddSingleton(new RenderLimits());
                services.AddSingleton<ReplyTextStore>();
                services.AddSingleton<ReplyRenderer>();
                services.AddSingleton<MatchCenter>();
                services.AddSingleton<ActionExecutor>();
                services.AddSingleton<ModuleExecutor>();
                services.AddSingleton<EventManager>();
                services.AddSingleton<ModuleManager>();
                services.AddRumModules([typeof(Startup).Assembly], [typeof(IReplyOverrideProvider)]);
                services.AddSingleton<IPlatformClient, QQClientConnector>();
                services.AddSingleton<IPlatformClient, KookClientConnector>();
                services.AddSingleton<MessageSender>();
                services.AddSingleton<IMessageSender>(provider => provider.GetRequiredService<MessageSender>());
                services.AddSingleton<PostReceiver>();
                services.AddSingleton<IRumTimer, RumTimer>();
                services.AddHostedService<Initializer>();
                configure?.Invoke(services);
                services.ValidateReplyProviders();
            })
            .Build();
        try {
            var modules = host.Services.GetRequiredService<ModuleManager>();
            foreach (var bundle in host.Services.GetServices<ModuleBundle>())
                modules.Load(bundle);
            return host;
        } catch {
            host.Dispose();
            throw;
        }
    }

    private static bool TryGetConfigPath(string[] args, string applicationDirectory, out string configPath) {
        configPath = Path.Combine(applicationDirectory, "AppSetting.json");
        if (args[0] is not ("run" or "check" or "probe"))
            return false;
        if (args.Length == 1)
            return true;
        if (args.Length != 3 || args[1] is not ("--config" or "--instance-dir") ||
            !Path.IsPathFullyQualified(args[2]))
            return false;

        try {
            string selected = Path.GetFullPath(args[2]);
            configPath = args[1] == "--config" ? selected : Path.Combine(selected, "AppSetting.json");
            return true;
        } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) {
            return false;
        }
    }
}
