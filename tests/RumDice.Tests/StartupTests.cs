using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class StartupTests {
    private const string OfflineConfig = """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""";

    [Fact]
    public void ConflictingSourceFailsDuringHostConstructionBeforeStartup() {
        using var temp = new TemporaryDirectory();
        var configPath = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(configPath, OfflineConfig);
        var launch = LaunchConfiguration.Load(configPath, run: false);
        var bundle = ModuleScanner.Scan("builtin", [typeof(Startup).Assembly]).Bundle;
        var duplicate = bundle.MessageRuleTable.First(rule => rule.Type == MessageMatchType.Exact);
        var error = Assert.Throws<InvalidOperationException>(() => Startup.BuildHost(launch, temp.Root,
            services => services.AddSingleton(new ModuleBundle("conflict", [duplicate], [], [], []))));
        Assert.Contains("冲突", error.Message);
        Assert.Contains(duplicate.Method.Name, error.Message);
    }

    [Fact]
    public async Task DefaultAndExplicitPathsUseTheSelectedFileAndReleaseIt() {
        using var temp = new TemporaryDirectory();
        string application = Directory.CreateDirectory(Path.Combine(temp.Root, "程序 and output")).FullName;
        string instance = Directory.CreateDirectory(Path.Combine(temp.Root, "外部 instance")).FullName;
        string defaultConfig = Path.Combine(application, "AppSetting.json");
        string selected = Path.Combine(instance, "AppSetting.json");
        File.WriteAllText(defaultConfig, OfflineConfig);
        File.WriteAllText(selected, OfflineConfig);

        var implicitResult = await Execute(application, "check");
        Assert.Equal(0, implicitResult.Code);
        Assert.Contains(defaultConfig, implicitResult.Output);
        var explicitResult = await Execute(application, "check", "--instance-dir", instance);
        Assert.Equal(0, explicitResult.Code);
        Assert.Contains(selected, explicitResult.Output);

        File.Move(selected, Path.Combine(instance, "original.json"));
        var missing = await Execute(application, "check", "--config", selected);
        Assert.Equal(1, missing.Code);
        Assert.Contains(selected, missing.Error);
        Assert.False(File.Exists(selected));

        File.WriteAllText(selected, """{"UserConfig":{"MaxThreadCount":0}}""");
        var edited = await Execute(application, "check", "--config", selected);
        Assert.Equal(1, edited.Code);
        Assert.Contains("UserConfig.MaxThreadCount", edited.Error);
    }

    [Theory]
    [InlineData("", "Invalid JSON")]
    [InlineData("null", "Invalid JSON")]
    [InlineData("{", "Invalid JSON")]
    [InlineData("{\"UserConfig\":null}", "UserConfig")]
    [InlineData("{\"ServerConfig\":{\"QQbot\":false,\"qqbot\":true}}", "ServerConfig")]
    [InlineData("{\"ServerConfig\":{\"QQbot\":true,\"Location\":\"https://example.invalid\"}}", "ServerConfig.Location")]
    [InlineData("{\"ServerConfig\":{\"KookToken\":\"private-marker\",\"Port\":\"private-marker\"}}", "ServerConfig.Port")]
    [InlineData("{\"ServerConfig\":{\"QQbot\":true,\"Port\":99999}}", "ServerConfig.Port")]
    [InlineData("{\"UserConfig\":{\"MinDuration\":10,\"MaxDuration\":1}}", "UserConfig.MinDuration")]
    [InlineData("{\"UserConfig\":{\"RecvWakeDuration\":0}}", "UserConfig.RecvWakeDuration")]
    [InlineData("{\"LoggerConfig\":{\"Level\":99}}", "LoggerConfig.Level")]
    [InlineData("{\"FileConfig\":{\"RepositoryRoot\":\"\"}}", "FileConfig.RepositoryRoot")]
    [InlineData("{\"FileConfig\":{\"RepositoryRoot\":\"\\\\File\"}}", "FileConfig.RepositoryRoot")]
    [InlineData("{\"FileConfig\":{\"RepositoryRoot\":\"/tmp/outside\"}}", "FileConfig.RepositoryRoot")]
    [InlineData("{\"FileConfig\":{\"RepositoryRoot\":\"../outside\"}}", "FileConfig.RepositoryRoot")]
    [InlineData("{\"FileConfig\":{\"RepositoryRoot\":\"C:/outside\"}}", "FileConfig.RepositoryRoot")]
    [InlineData("{\"FileConfig\":{\"RepositoryRoot\":\"File/\"}}", "FileConfig.RepositoryRoot")]
    [InlineData("{\"FileConfig\":{\"ReplyTable\":\"../secret.json\"}}", "FileConfig.ReplyTable")]
    [InlineData("{\"FileConfig\":{\"ReplyTable\":\"/etc/passwd\"}}", "FileConfig.ReplyTable")]
    [InlineData("{\"FileConfig\":{\"ReplyTable\":\"\\\\System\\\\Text\\\\ReplyTable.json\"}}", "FileConfig.ReplyTable")]
    public async Task InvalidConfigurationFailsWithSafeDiagnostics(string json, string location) {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(path, json);
        var result = await Execute(temp.Root, "check");
        Assert.Equal(1, result.Code);
        Assert.Contains(path, result.Error);
        Assert.Contains(location, result.Error);
        Assert.DoesNotContain("private-marker", result.Error);
        Assert.Equal(json, File.ReadAllText(path));
        Assert.False(Directory.Exists(Path.Combine(temp.Root, "File")));
    }

    [Fact]
    public async Task OnlyRunUsesTheHostAndRequiresEnabledPlatformCredentials() {
        using var temp = new TemporaryDirectory();
        string path = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":false,"KOOKbot":true,"KookToken":"xxx"}}""");
        Assert.Equal(0, (await Execute(temp.Root, "check")).Code);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await Startup.ExecuteAsync(["probe"], temp.Root, output, error));
        Assert.Contains("kook failed", output.ToString());
        Assert.DoesNotContain("xxx", output.ToString() + error);
        Assert.Equal(2, (await Execute(temp.Root, "check", "--config", "relative.json")).Code);
        Assert.Equal(2, (await Execute(temp.Root, "run", "--unsupported", path)).Code);
        Assert.Equal(2, (await Execute(temp.Root, "run", "--config", path, "--instance-dir", temp.Root)).Code);
        Assert.Contains("Usage", (await Execute(temp.Root)).Output);

        File.WriteAllText(path, OfflineConfig);
        var disabled = await Execute(temp.Root, "run");
        Assert.Equal(1, disabled.Code);
        Assert.Contains("Enable a platform", disabled.Error);
    }

    [Theory]
    [InlineData("missing", true, false)]
    [InlineData("empty", false, true)]
    [InlineData("partial", true, true)]
    public async Task NormalHostReachesOnlyEnabledPlatformConnectorsWithoutCreatingMissingResources(
        string resources, bool qqEnabled, bool kookEnabled) {
        using var temp = new TemporaryDirectory();

        string instance = Directory.CreateDirectory(Path.Combine(temp.Root, "instance")).FullName;
        string root = Path.Combine(instance, "File");
        if (resources != "missing")
            Directory.CreateDirectory(root);
        byte[]? originalDeckBytes = null;
        byte[]? originalCharacterBytes = null;
        if (resources == "partial") {
            string deck = Directory.CreateDirectory(Path.Combine(root, "Deck")).FullName;
            string deckPath = Path.Combine(deck, "AllDeck.json");
            File.WriteAllText(deckPath,
                """{"fileType":"Deck","readType":3,"table":{"existing":["untouched entry"]}}""");
            originalDeckBytes = File.ReadAllBytes(deckPath);
            string characters = Directory.CreateDirectory(Path.Combine(root, "Character")).FullName;
            string characterPath = Path.Combine(characters, "CharacterList.json");
            File.WriteAllText(characterPath,
                """{"fileType":"CharacterList","readType":1,"table":{"德洛莉丝":{"name":"德洛莉丝","table":{}}}}""");
            originalCharacterBytes = File.ReadAllBytes(characterPath);
        }

        string config = Path.Combine(instance, "AppSetting.json");
        File.WriteAllText(config, System.Text.Json.JsonSerializer.Serialize(new {
            ServerConfig = new {
                QQbot = qqEnabled,
                QQAppId = "1234567",
                QQAppSecretEnv = "RUMDICE_STARTUP_TEST_SECRET",
                KOOKbot = kookEnabled,
                KookToken = "fixture-credential"
            }
        }));
        var timerCalls = new List<string>();
        var previous = Environment.GetEnvironmentVariable("RUMDICE_STARTUP_TEST_SECRET");
        Environment.SetEnvironmentVariable("RUMDICE_STARTUP_TEST_SECRET", "fixture");
        RecordingPlatformClient[] clients = [];

        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        try {
            using var error = new StringWriter();
            var runResult = await Startup.ExecuteAsync(["run", "--config", config], temp.Root, TextWriter.Null, error, async settings => {
                // A second read during Host construction would fail.
                File.Move(config, config + ".used");
                using var host = Startup.BuildHost(settings, temp.Root, services => {
                    var server = settings.Env.Setting.ServerConfig;
                    clients = [new(Platform.QQ, server.QQbot), new(Platform.Kook, server.KOOKbot)];
                    services.RemoveAll<IPlatformClient>();
                    foreach (var client in clients)
                        services.AddSingleton<IPlatformClient>(client);
                    services.AddSingleton(InterfaceStub.Create<IRumTimer>((method, args) => {
                        timerCalls.Add(method.Name);
                        switch (method.Name) {
                            case nameof(IRumTimer.PrepareSchedules):
                                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<TimerRule>>(args![0]));
                                return Array.Empty<TimerItem>();
                            case nameof(IRumTimer.CommitSchedules):
                                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<TimerItem>>(args![0]));
                                return null;
                            case nameof(IRumTimer.StartTimer):
                                return ValueTask.CompletedTask;
                            default:
                                throw new InvalidOperationException(method.Name);
                        }
                    }));
                });
                await host.StartAsync();
                await host.StopAsync();
            });
            Assert.Equal(0, runResult);
            Assert.Empty(error.ToString());
        } finally {
            Environment.SetEnvironmentVariable("RUMDICE_STARTUP_TEST_SECRET", previous);
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }

        Assert.Equal([nameof(IRumTimer.PrepareSchedules), nameof(IRumTimer.CommitSchedules),
            nameof(IRumTimer.StartTimer)], timerCalls);
        Assert.Equal(qqEnabled ? 1 : 0, clients[0].Starts);
        Assert.Equal(kookEnabled ? 1 : 0, clients[1].Starts);
        foreach (var client in clients)
            Assert.Equal(client.IsEnabled, client.OnReceived?.Target is PostReceiver);
        if (resources == "missing")
            Assert.False(Directory.Exists(root));
        Assert.True(Directory.Exists(Path.Combine(instance, "Log")));
        if (!OperatingSystem.IsWindows())
            Assert.False(Directory.Exists(instance + @"\File"));

        var files = Directory.GetFiles(temp.Root, "*.json", SearchOption.AllDirectories);
        Assert.Equal(resources == "partial" ? 2 : 0, files.Length);
        if (resources == "partial") {
            Assert.Equal(originalDeckBytes, File.ReadAllBytes(Path.Combine(root, "Deck", "AllDeck.json")));
            Assert.Equal(originalCharacterBytes, File.ReadAllBytes(Path.Combine(root, "Character", "CharacterList.json")));
        }
    }

    [Fact]
    public async Task LegacyGatewayFieldsWarnWhenOfficialSettingsArePresent() {
        using var temp = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(temp.Root, "AppSetting.json"),
            """{"ServerConfig":{"QQbot":true,"KOOKbot":false,"QQAppId":"123456","Location":"localhost","Port":8080}}""");
        var result = await Execute(temp.Root, "check");
        Assert.Equal(0, result.Code);
        Assert.Contains("Location/Port", result.Error);
        Assert.DoesNotContain("123456", result.Error);
    }

    [Fact]
    public async Task ShutdownRequestedBeforeStartupIsANormalExit() {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(path, OfflineConfig);
        var host = Startup.BuildHost(LaunchConfiguration.Load(path, run: false), temp.Root);
        host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        await Startup.RunUntilStoppedAsync(host).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task FailedHostStartupDoesNotExposeConnectionDetails() {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":false,"KOOKbot":true,"KookToken":"fixture"}}""");
        using var error = new StringWriter();
        int result = await Startup.ExecuteAsync(["run"], temp.Root, TextWriter.Null, error,
            _ => throw new InvalidOperationException("test-only connection marker"));
        Assert.Equal(1, result);
        Assert.Contains("Host startup failed", error.ToString());
        Assert.DoesNotContain("test-only connection marker", error.ToString());
    }

    private static async Task<(int Code, string Output, string Error)> Execute(string root, params string[] args) {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Startup.ExecuteAsync(args, root, output, error, _ =>
            throw new InvalidOperationException("Unexpected Host startup."));
        return (code, output.ToString(), error.ToString());
    }
}
