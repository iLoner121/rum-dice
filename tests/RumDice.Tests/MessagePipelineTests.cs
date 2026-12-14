using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class MessagePipelineTests : IDisposable {
    private readonly TemporaryDirectory _temp = new();
    private readonly RoutingFixture _routing = new();
    private readonly List<string> _diagnostics = [];
    private readonly IRumLogger _logger;
    private readonly RuntimeEnv _env;

    public MessagePipelineTests() {
        _logger = InterfaceStub.Create<IRumLogger>((method, _) => {
            if (method.Name is "Warn" or "Error")
                _diagnostics.Add(method.Name);
            return null;
        });
        Assert.True(RuntimeEnv.TryCreate(_temp.Root, new AppSetting(), out var env, out _));
        _env = env!;
    }

    public void Dispose() {
        _routing.Dispose();
        _temp.Dispose();
    }

    private MessageSender CreateSender(params IPlatformClient[] clients) =>
        new(_env, _routing.Processor, clients, _logger);

    [Fact]
    public async Task FirstOperationBypassesExpansionAndReachesOnlyItsPlatform() {
        var qq = new RecordingPlatformClient(BotType.QQbot);
        var kook = new RecordingPlatformClient(BotType.KOOKbot);
        using var sender = CreateSender(kook, qq);
        var operation = new RecallMsgSend(42) { Msg = "{split}{draw:untouched}" };

        await sender.SendOperationAsync(operation);
        await sender.DrainOnceAsync(applyDelay: false);

        Assert.Same(operation, Assert.Single(qq.Sent));
        Assert.Equal("{split}{draw:untouched}", operation.Msg);
        Assert.Equal(42, operation.MessageID);
        Assert.Empty(kook.Sent);
        Assert.Empty(_diagnostics);
    }

    [Fact]
    public async Task BatchClonesMessageSegmentsAndPreservesOperationIdentityAndOrder() {
        _routing.Manager.Load(_routing.Bundle);
        var kook = new RecordingPlatformClient(BotType.KOOKbot);
        using var sender = CreateSender(kook);
        var template = new KookSend(KookMsgType.Text) {
            GroupID = 123, Msg = "{draw:a+b}{SPLIT}{%draw:a+b}"
        };
        var operation = new KookSend { Msg = "{split}" };
        await sender.SendMessageAsync([null!, template, new KookSend { Msg = null! }]);
        await sender.SendOperationAsync([null!, operation]);
        await sender.DrainOnceAsync(applyDelay: false);

        Assert.Equal(["value(draw:a+b)", "value(draw:a+b)", "", "{split}"], kook.Sent.Select(s => s.Msg));
        Assert.Equal("{draw:a+b}{SPLIT}{%draw:a+b}", template.Msg);
        Assert.All(kook.Sent.Take(2), part => {
            Assert.NotSame(template, part);
            Assert.Equal(123, part.GroupID);
            Assert.Equal(KookMsgType.Text, Assert.IsType<KookSend>(part).KookMsgType);
        });
        Assert.Same(operation, kook.Sent.Last());
        Assert.Equal(2, _routing.Log.Disposed);
    }

    [Fact]
    public void DuplicatePlatformsFailDuringConstructionEvenIfDisabled() {
        var error = Assert.Throws<InvalidOperationException>(() => CreateSender(
            new RecordingPlatformClient(BotType.QQbot), new RecordingPlatformClient(BotType.QQbot, false)));
        Assert.Contains(nameof(BotType.QQbot), error.Message);
    }

    [Fact]
    public async Task MissingDisabledAndFailingPlatformsDoNotBlockSubsequentSends() {
        var disabled = new RecordingPlatformClient(BotType.KOOKbot, false);
        var qq = new RecordingPlatformClient(BotType.QQbot) {
            BeforeSend = send => send.Msg == "fail"
                ? ValueTask.FromException(new IOException("send failed"))
                : ValueTask.CompletedTask
        };
        using var sender = CreateSender(qq, disabled);
        await sender.SendMessageAsync([
            new Send { BotType = (BotType)999 },
            new KookSend(),
            new OneBotSend { Msg = "fail" },
            new OneBotSend { Msg = "ok" }
        ]);
        await sender.DrainOnceAsync(applyDelay: false);
        Assert.Equal(["Warn", "Warn", "Error"], _diagnostics);
        Assert.Empty(disabled.Sent);
        Assert.Equal("ok", Assert.Single(qq.Sent).Msg);
    }

    [Fact]
    public async Task InvalidSourceAndEmptyRequestsNeverEnterTheQueue() {
        var client = new RecordingPlatformClient(BotType.QQbot);
        using var sender = CreateSender(client);
        await sender.SendMessageAsync("reply", new Post());
        await sender.SendMessageAsync((Send)null!);
        await sender.SendMessageAsync((IReadOnlyList<Send>)null!);
        await sender.SendMessageAsync([]);
        await sender.SendOperationAsync((Send)null!);
        await sender.SendOperationAsync((IReadOnlyList<Send>)null!);
        await sender.SendOperationAsync([]);
        await sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(client.Sent);
        Assert.Equal(["Error"], _diagnostics);
    }

    [Fact]
    public async Task CancellationBeforeEnqueueOrDrainDoesNotLosePendingWork() {
        var client = new RecordingPlatformClient(BotType.QQbot);
        using var sender = CreateSender(client);
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await sender.SendOperationAsync(new RecallMsgSend(1), cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await sender.SendMessageAsync(new OneBotSend(), cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await sender.SendOperationAsync([new RecallMsgSend(3), new RecallMsgSend(4)], cancelled));
        await sender.SendOperationAsync(new RecallMsgSend(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await sender.DrainOnceAsync(applyDelay: false, cancelled));
        Assert.Empty(client.Sent);
        await sender.DrainOnceAsync(applyDelay: false);
        Assert.Equal(2, Assert.IsType<RecallMsgSend>(Assert.Single(client.Sent)).MessageID);
    }

    [Fact]
    public async Task BusySenderPreventsReentryWithoutBlockingOtherInstances() {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new RecordingPlatformClient(BotType.QQbot) {
            BeforeSend = send => send.Msg == "one" ? new ValueTask(release.Task) : ValueTask.CompletedTask
        };
        var second = new RecordingPlatformClient(BotType.QQbot);
        using var a = CreateSender(first);
        using var b = CreateSender(second);
        await a.SendMessageAsync([new OneBotSend { Msg = "one" }, new OneBotSend { Msg = "two" }]);
        await b.SendMessageAsync(new OneBotSend { Msg = "other" });

        var pending = a.DrainOnceAsync(applyDelay: false);
        try {
            Assert.False(pending.IsCompleted);
            await a.DrainOnceAsync(applyDelay: false);
            await b.DrainOnceAsync(applyDelay: false);
            Assert.Empty(first.Sent);
            Assert.Equal("other", Assert.Single(second.Sent).Msg);
        } finally {
            release.SetResult();
            await pending;
        }
        Assert.Equal(["one", "two"], first.Sent.Select(s => s.Msg));
    }

    [Fact]
    public void ReceiverQueuesAreIndependentAndTimersCanBeStoppedRepeatedly() {
        _routing.Manager.Load(_routing.Bundle);
        using var a = new MessageReceiver(_env, _routing.Events, _logger);
        using var b = new MessageReceiver(_env, _routing.Events, _logger);
        using var sender = CreateSender();
        a.Start();
        a.Start();
        sender.Start();
        sender.Start();
        a.Stop();
        sender.Stop();
        a.Stop();
        sender.Stop();

        var first = new Post();
        var second = new Post();
        a.Enqueue(first, AllType.Honor);
        b.Enqueue(second, AllType.Honor);
        b.ProcessPending();
        Assert.Same(second, Assert.Single(_routing.Sender.Sent).Context);
        a.ProcessPending();
        Assert.Equal([second, first], _routing.Sender.Sent.Select(item => item.Context));
    }

    [Theory]
    [InlineData(MsgType.Group, 1, 2, MsgType.Group)]
    [InlineData(MsgType.Private, 1, 2, MsgType.Private)]
    [InlineData(MsgType.None, 1, 2, MsgType.Private)]
    [InlineData(MsgType.None, 0, 2, MsgType.Group)]
    [InlineData(MsgType.None, 0, 0, MsgType.None)]
    public void ExplicitTargetPrecedesUserAndGroupFallbacks(MsgType type, long user, long group, MsgType expected) {
        var send = new Send { MsgType = type, UserID = user, GroupID = group };
        Assert.Equal(expected, MsgHelper.GetSendTarget(send));
    }

    // 显式注册测试来源，避免改变扫描器夹具的模块与规则数量。
    private sealed class Probe {
        public List<string> Calls { get; } = [];

        public Send Start(Post post) {
            Calls.Add("start");
            return new OneBotSend { UserID = 1, Msg = "ready" };
        }

        public void PrivateMsg(Post post) => Calls.Add("private");
        public void GroupMsg(Post post) => Calls.Add("group");
        public void Msg(Post post) => Calls.Add("msg");
        public void Post(Post post) => Calls.Add("post");
        public void GroupRecall(Post post) => Calls.Add("recall");

        public string Reply(Post post) {
            Calls.Add("reply");
            return "牌面{split}{draw:测试}";
        }

        public static ModuleBundle Bundle() {
            var type = typeof(Probe);
            var activator = DIModuleActivator.Default;
            AllType[] events = [AllType.Start, AllType.PrivateMsg, AllType.GroupMsg, AllType.Msg,
                AllType.Post, AllType.GroupRecall];
            var bindings = events
                .Select(e => new EventBinding(e, "probe", type, type.GetMethod(e.ToString())!, activator))
                .ToArray();
            var rule = new MessageRule("probe", type, type.GetMethod(nameof(Reply))!, activator,
                1, ChatScope.Both, MessageMatchType.Exact, ["probe"]);
            return new ModuleBundle("probe", [rule], [], bindings, []);
        }
    }

    [Fact]
    public async Task HostRoutesInboundEventsInOrderAndExpandsRepliesBeforePlatformDelivery() {
        string config = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":true,"KOOKbot":true}}""");
        string deck = Directory.CreateDirectory(Path.Combine(_temp.Root, "File", "Deck")).FullName;
        File.WriteAllText(Path.Combine(deck, "AllDeck.json"), """{"fileType":"Deck","table":{"测试":["愚者"]}}""");
        var probe = new Probe();
        var qq = new RecordingPlatformClient(BotType.QQbot);
        var kook = new RecordingPlatformClient(BotType.KOOKbot);
        using var host = Startup.BuildHost(LaunchConfiguration.Load(config, run: false), _temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(qq);
            services.AddSingleton<IPlatformClient>(kook);
            services.AddSingleton(probe);
            services.AddSingleton(Probe.Bundle());
        });
        var receiver = host.Services.GetRequiredService<MessageReceiver>();
        var sender = host.Services.GetRequiredService<MessageSender>();
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        try {
            await host.StartAsync();
            // 保留宿主接好的真实回调，测试手动驱动队列，避免与定时器竞速。
            receiver.Stop();
            sender.Stop();
            Assert.Empty(qq.Sent);
            qq.OnReceived!(new PrivateMsg {
                MsgType = MsgType.Private, BotType = BotType.QQbot, UserID = 11, Msg = "probe"
            }, AllType.PrivateMsg);
            kook.OnReceived!(new GroupMsg {
                MsgType = MsgType.Group, BotType = BotType.KOOKbot, GroupID = 22, Msg = "probe"
            }, AllType.GroupMsg);
            qq.OnReceived(new GroupRecallNotice { BotType = BotType.QQbot, GroupID = 33 }, AllType.GroupRecall);
            receiver.ProcessPending();
            await sender.DrainOnceAsync(applyDelay: false);
            await host.StopAsync();
        } finally {
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }

        Assert.Equal(["start", "private", "msg", "post", "reply", "group", "msg", "post", "reply", "post", "recall"],
            probe.Calls);
        Assert.Equal("ready", qq.Sent[0].Msg);
        Assert.Equal(["牌面", "愚者"], qq.Sent.Skip(1).Take(2).Select(send => send.Msg));
        Assert.All(qq.Sent.Skip(1).Take(2), send => Assert.Equal(11, send.UserID));
        Assert.Equal(4, qq.Sent.Count);
        Assert.Equal(33, qq.Sent.Last().GroupID);
        Assert.Equal(["牌面", "愚者"], kook.Sent.Select(send => send.Msg));
        Assert.All(kook.Sent, send => Assert.Equal(22, send.GroupID));
        Assert.False(Enum.IsDefined((AllType)200));
    }
}
