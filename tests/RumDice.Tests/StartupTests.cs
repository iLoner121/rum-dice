using Microsoft.Extensions.DependencyInjection;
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
    [InlineData("{\"FileConfig\":{\"ReturnWordTable\":\"../secret.json\"}}", "FileConfig.ReturnWordTable")]
    [InlineData("{\"FileConfig\":{\"ReturnWordBackup\":\"/etc/passwd\"}}", "FileConfig.ReturnWordBackup")]
    [InlineData("{\"FileConfig\":{\"DefaultRes\":\"\\\\System\\\\Text\\\\DefaultRes.json\"}}", "FileConfig.DefaultRes")]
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
        var run = await Execute(temp.Root, "run");
        Assert.Equal(1, run.Code);
        Assert.Contains("ServerConfig.KookToken", run.Error);
        Assert.DoesNotContain("xxx", run.Error);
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
                Location = "::1",
                Port = 8080,
                KOOKbot = kookEnabled,
                KookToken = "fixture-credential"
            }
        }));
        var calls = new List<string>();
        var timerCalls = new List<string>();
        // The real connectors resolve the pipeline before contacting their platforms.
        IServiceProvider BeforeConnection(string platform) => InterfaceStub.Create<IServiceProvider>((method, args) => {
            Assert.Equal(nameof(IServiceProvider.GetService), method.Name);
            Assert.Equal(typeof(IMsgPipeline), Assert.Single(args!));
            calls.Add(platform);
            throw new InvalidOperationException("test-only connection marker");
        });

        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        try {
            using var error = new StringWriter();
            var runResult = await Startup.ExecuteAsync(["run", "--config", config], temp.Root, TextWriter.Null, error, async settings => {
                // A second read during Host construction would fail.
                File.Move(config, config + ".used");
                using var host = Startup.BuildHost(settings, temp.Root, services => {
                    services.AddSingleton(provider => new QQClientConnector(
                        BeforeConnection("QQ"), provider.GetRequiredService<IRumLogger>()));
                    services.AddSingleton(provider => new KookClientConnector(
                        BeforeConnection("KOOK"), provider.GetRequiredService<IRumLogger>()));
                    services.AddSingleton(InterfaceStub.Create<IMsgPipeline>((method, args) => {
                        Assert.Equal(nameof(IMsgPipeline.Initialize), method.Name);
                        Assert.Equal(0, args![0]);
                        return ValueTask.CompletedTask;
                    }));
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
            });
            Assert.Equal(1, runResult);
            Assert.Contains("Host startup failed", error.ToString());
            Assert.DoesNotContain("test-only connection marker", error.ToString());
        } finally {
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }

        Assert.Equal([nameof(IRumTimer.PrepareSchedules), nameof(IRumTimer.CommitSchedules),
            nameof(IRumTimer.StartTimer)], timerCalls);
        Assert.Equal(qqEnabled, calls.Contains("QQ"));
        Assert.Equal(kookEnabled, calls.Contains("KOOK"));
        Assert.Equal((qqEnabled ? 1 : 0) + (kookEnabled ? 1 : 0), calls.Count);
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

    private static async Task<(int Code, string Output, string Error)> Execute(string root, params string[] args) {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Startup.ExecuteAsync(args, root, output, error, _ =>
            throw new InvalidOperationException("Unexpected Host startup."));
        return (code, output.ToString(), error.ToString());
    }
}
