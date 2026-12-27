using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class ReplyTextStoreTests : IDisposable {
    private readonly TemporaryDirectory _temp = new();
    private readonly RecordingPlatformClient _platform = new(Platform.QQ);
    private string PathToFile => Path.Combine(_temp.Root, "File/System/Text/ReplyTable.json");
    private string Config => Path.Combine(_temp.Root, "AppSetting.json");

    public void Dispose() => _temp.Dispose();

    private async Task<IHost> Start(string? json, params TestReplyProvider[] providers) {
        File.WriteAllText(Config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        if (json != null) {
            Directory.CreateDirectory(Path.GetDirectoryName(PathToFile)!);
            File.WriteAllText(PathToFile, json);
        }
        var host = Startup.BuildHost(LaunchConfiguration.Load(Config, false), _temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(_platform);
            foreach (var provider in providers)
                services.AddSingleton<IReplyOverrideProvider>(provider);
        });
        await host.Services.GetRequiredService<DataCenter>().ScanAll();
        host.Services.GetRequiredService<ReplyTextStore>().Load();
        return host;
    }

    private async Task Send(IHost host, string text) {
        await host.Services.GetRequiredService<PostReceiver>().DispatchAsync(TestMessages.Direct(text));
        await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
    }

    [Fact]
    public async Task DefaultEchoReturnsOnlyTheLiteralArgumentInItsOriginalChat() {
        using var host = await Start(null);
        await Send(host, "你好");
        await Send(host, "echo");
        await Send(host, "echo   ");
        await Send(host, "echo 你好");
        var reply = Assert.Single(_platform.Sent);
        Assert.Equal("你好", reply.Text);
        Assert.Equal(TestMessages.Direct().Target, reply.Target);

        const string text = "第一行  保留空格\n{player}{split}{draw:奖励}";
        var message = TestMessages.Group("echo " + text);
        await host.Services.GetRequiredService<PostReceiver>().DispatchAsync(message);
        await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
        Assert.Equal(2, _platform.Sent.Count);
        Assert.Equal(text, _platform.Sent[1].Text);
        Assert.Equal(message.Target, _platform.Sent[1].Target);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("broken")]
    [InlineData("""{"fileType":"Other","table":{"Example.TestEcho":"BAD"}}""")]
    [InlineData("""{"fileType":"ReplyTable","table":[]}""")]
    [InlineData("""{"fileType":"ReplyTable","table":{"Example.TestEcho":"BAD","Example.TestEcho":"duplicate"}}""")]
    [InlineData("""{"fileType":"ReplyTable","table":{"Example.TestEcho":22}}""")]
    [InlineData("""{"fileType":"ReplyTable","table":{"Example.TestEcho":"{1}"}}""")]
    [InlineData("""{"fileType":"ReplyTable","table":{"Example.TestEcho":"{bad"}}""")]
    public async Task InvalidOrMissingTableFallsBackWithoutWriting(string? json) {
        using var host = await Start(json);
        await Send(host, "  。EcHo  {draw:奖励}(split){split}");
        Assert.Equal("{draw:奖励}(split){split}", Assert.Single(_platform.Sent).Text);
        if (json == null)
            Assert.False(File.Exists(PathToFile));
        else
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(json), File.ReadAllBytes(PathToFile));
    }

    [Fact]
    public async Task MissingDeckFilesReturnEmptyStateWithoutGeneratingAnAggregate() {
        using var host = await Start(null);
        await host.Services.GetRequiredService<EventManager>().HandleEvent(EventType.Start);
        await Send(host, "牌堆");
        await Send(host, ".draw 未知");
        Assert.Equal(["暂无可用牌堆。", "没有这个名字的牌堆哦"], _platform.Sent.Select(s => s.Text));
        Assert.False(File.Exists(Path.Combine(_temp.Root, "File/Deck/AllDeck.json")));
    }

    [Fact]
    public async Task DeckCommandsWorkWithoutAReplyTableAndLeaveResourcesUntouched() {
        var dir = Directory.CreateDirectory(Path.Combine(_temp.Root, "File/Deck"));
        string path = Path.Combine(dir.FullName, "Only.json");
        const string deck = """{"fileType":"Deck","table":{"测试":["原文"]}}""";
        File.WriteAllText(path, deck);
        using var host = await Start(null);
        await host.Services.GetRequiredService<EventManager>().HandleEvent(EventType.Start);
        await Send(host, "deck");
        await Send(host, ".draw 测试");
        Assert.Equal(["目前共有 1 副牌堆。\n测试", "抽牌结果：原文"], _platform.Sent.Select(s => s.Text));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(deck), File.ReadAllBytes(path));
        Assert.Single(dir.GetFiles());
        Assert.False(File.Exists(PathToFile));
    }

    [Fact]
    public async Task LegacyFilesAndSettingsNeverSupplyRepliesOrGetRewritten() {
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(PathToFile)!).FullName;
        const string legacy = """
            {"fileType":"ReturnWordTable","table":{"Example.TestEcho":{"default":"old"}}}
            """;
        var names = new[] { "DefaultRes.json", "ReturnWordBackup.json", "ReturnWordTable.json" };
        foreach (var name in names)
            File.WriteAllText(Path.Combine(directory, name), legacy);
        File.WriteAllText(Config, """
            {"FileConfig":{"ReturnWordTable":"../ignored.json","ReturnWordBackup":123,"DefaultRes":false}}
            """);
        var launch = LaunchConfiguration.Load(Config, false);
        Assert.Equal("System/Text/ReplyTable.json", launch.Settings.FileConfig.ReplyTable);
        using var host = await Start(null);
        await Send(host, "echo hi");
        Assert.Equal("hi", Assert.Single(_platform.Sent).Text);
        Assert.Equal(names, Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var name in names)
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(legacy), File.ReadAllBytes(Path.Combine(directory, name)));
    }

    [Fact]
    public async Task SelectionStopsAtFirstValidProviderAndUsesFrozenUserPlanAfterSwitch() {
        const string table = """
            {"fileType":"ReplyTable","table":{"Example.TestEcho":"用户 {0}","Example.TestKeyWord3":{"default":"bad"},"x":false}}
            """;
        var calls = new List<string>();
        string? active = "{player}：{text}";
        TestReplyProvider Provider(string id, int priority, Func<string?> find) =>
            new(id, priority, (_, _, _, _) => {
                calls.Add(id);
                return find();
            });
        using var host = await Start(table, Provider("z", 0, () => active), Provider("a", 0, () => "{99}"),
            Provider("error", -1, () => throw new IOException("hidden")), Provider("last", 1, () => null));
        await Send(host, "echo hi");
        Assert.Equal(["error", "a", "z"], calls);
        calls.Clear();
        active = null;
        Assert.Equal(table, File.ReadAllText(PathToFile));
        File.Delete(PathToFile);
        await host.Services.GetRequiredService<DataCenter>().ScanAll();
        host.Services.GetRequiredService<ReplyTextStore>().Load();
        await Send(host, "echo hi");
        Assert.Equal(["error", "a", "z", "last"], calls);
        await Send(host, "replytest");
        Assert.Equal(["name：hi", "用户 hi", "TestKeyWord3的参数"], _platform.Sent.Select(s => s.Text));
        calls.Clear();
        await host.Services.GetRequiredService<PostReceiver>().DispatchAsync(TestMessages.Group("问候测试!"));
        await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
        Assert.Equal(4, _platform.Sent.Count);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task ConcurrentRequestsNeverReuseDynamicPlansOrHistory() {
        var observations = new ConcurrentBag<Guid>();
        var provider = new TestReplyProvider("p", 1, (post, context, target, _) => {
            observations.Add(context.TraceId);
            return post is Message message && message.Target == target && context.Current.Id == 1
                ? (target.EndpointType == "group" ? "群{text}" : "私{text}") : "invalid";
        });
        using var host = await Start(null, provider);
        var receiver = host.Services.GetRequiredService<PostReceiver>();
        await Task.WhenAll(Enumerable.Range(0, 64).Select(i => Task.Run(async () => {
            var message = i % 2 == 0 ? TestMessages.Group($"echo {i}") : TestMessages.Direct($"echo {i}");
            await receiver.DispatchAsync(message);
        })));
        await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
        Assert.Equal(64, observations.Distinct().Count());
        Assert.Equal(64, _platform.Sent.Count);
        Assert.All(_platform.Sent, s => Assert.StartsWith(s.Target!.EndpointType == "group" ? "群" : "私", s.Text));
    }

    [Fact]
    public async Task ReadOnlyFileKeepsItsOriginalBytesDuringLoadAndRendering() {
        const string table = """{"fileType":"ReplyTable","table":{"Example.TestEcho":"{text}{split}{text}"}}""";
        Directory.CreateDirectory(Path.GetDirectoryName(PathToFile)!);
        File.WriteAllText(PathToFile, table);
        File.SetAttributes(PathToFile, FileAttributes.ReadOnly);
        try {
            using var host = await Start(null);
            await Send(host, "echo {split}");
            Assert.Equal(["{split}", "{split}"], _platform.Sent.Select(s => s.Text));
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(table), File.ReadAllBytes(PathToFile));
        } finally {
            File.SetAttributes(PathToFile, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData("""{"FileConfig":{"ReplyTable":"../out.json"}}""")]
    [InlineData("""{"FileConfig":{"ReplyTable":123}}""")]
    public void RejectsInvalidConfigurationBeforeScanning(string json) {
        File.WriteAllText(Config, json);
        Assert.Throws<InvalidDataException>(() => LaunchConfiguration.Load(Config, false));
    }

    [Fact]
    public void DuplicateProvidersAndScopedRegistrationsAreRejected() {
        var p = new TestReplyProvider("same", 0, (_, _, _, _) => null);
        Assert.Throws<InvalidOperationException>(() => new RoutingFixture(null, p, p));
        var services = new ServiceCollection();
        services.AddScoped<IReplyOverrideProvider>(_ => p);
        Assert.Throws<InvalidOperationException>(() => services.ValidateReplyProviders());
    }
}
