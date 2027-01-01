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
        new(_env, clients, _logger);

    [Fact]
    public async Task ActionExecutorForwardsPreparedRepliesUnchanged() {
        var sender = new RecordingSender();
        var executor = new ActionExecutor(sender.Client);
        var source = TestMessages.Group();
        var reply = new Reply("{player}(split)literal") { QuoteId = "quote" }.Bind(source);
        await executor.ExecuteAsync(new BotAction[] { reply }, default);
        Assert.Same(reply, Assert.Single(sender.Sent));
        Assert.Same(source.Link, reply.Link);
        Assert.Equal("{player}(split)literal", reply.Text);
        Assert.Equal("quote", reply.QuoteId);
    }

    [Fact]
    public async Task FirstSendAndBatchRouteByTargetAndKeepOrderAndQuoteOnlyOnce() {
        var qq = new RecordingPlatformClient(Platform.QQ);
        var kook = new RecordingPlatformClient(Platform.Kook);
        using var sender = CreateSender(kook, qq);
        var reply = TestMessages.ToGroup("one(split)two") with { QuoteId = "-2" };
        await sender.SendMessageAsync(reply);
        var batch = new[] { TestMessages.ToGroup("{split}"), TestMessages.ToGroup("{player}") };
        await sender.SendMessageAsync(batch);
        await sender.DrainOnceAsync(false);
        Assert.Empty(kook.Sent);
        Assert.Equal(["one(split)two", "{split}", "{player}"], qq.Sent.Select(item => item.Text));
        Assert.Same(reply, qq.Sent[0]);
        Assert.Same(batch[0], qq.Sent[1]);
        Assert.Same(batch[1], qq.Sent[2]);
        Assert.Equal("-2", qq.Sent[0].QuoteId);
        Assert.Null(qq.Sent[1].QuoteId);
        Assert.Equal("one(split)two", reply.Text);
        Assert.All(qq.Sent, part => Assert.Equal(reply.Target, part.Target));
    }

    [Fact]
    public void DuplicateConnectionsFailDuringConstructionEvenIfDisabled() {
        var error = Assert.Throws<InvalidOperationException>(() => CreateSender(
            new RecordingPlatformClient(Platform.QQ), new RecordingPlatformClient(Platform.QQ, false)));
        Assert.Contains("qq", error.Message);
    }

    [Fact]
    public async Task MissingDisabledAndFailingPlatformsDoNotBlockSubsequentSends() {
        var disabled = new RecordingPlatformClient(Platform.Kook, false);
        var qq = new RecordingPlatformClient(Platform.QQ) {
            OnSend = reply => reply.Text switch {
                "fail" => ValueTask.FromException<SendResult>(new IOException("send failed")),
                "reject" => ValueTask.FromResult(SendResult.Rejected("目标拒绝")),
                "throttle" => ValueTask.FromResult(SendResult.RateLimited("触发限流", TimeSpan.FromSeconds(2))),
                _ => ValueTask.FromResult(SendResult.Sent("msg-ok"))
            }
        };

        using var sender = CreateSender(qq, disabled);
        await sender.SendMessageAsync([
            TestMessages.ToGroup("absent", "missing"),
            new Reply { Text = "off", Target = new Target(Platform.Kook, "kook", "channel", "22") },
            TestMessages.ToGroup("fail"),
            TestMessages.ToGroup("reject"),
            TestMessages.ToGroup("throttle"),
            TestMessages.ToGroup("ok")
        ]);
        var results = await sender.DrainOnceAsync(applyDelay: false);
        Assert.Equal(["Warn", "Warn", "Error"], _diagnostics);
        Assert.Equal([
            SendStatusType.Rejected,
            SendStatusType.Disconnected,
            SendStatusType.Unknown,
            SendStatusType.Rejected,
            SendStatusType.RateLimited,
            SendStatusType.Sent
        ], results.Select(r => r.Status));
        Assert.Equal(TimeSpan.FromSeconds(2), results[4].RetryAfter);
        Assert.Equal("msg-ok", results[5].MessageId);
        Assert.Empty(disabled.Sent);
        Assert.Equal("ok", Assert.Single(qq.Sent).Text);
    }

    [Fact]
    public async Task ActiveSendingRequiresATargetBeforeProcessingTheBatch() {
        var client = new RecordingPlatformClient(Platform.QQ);
        using var sender = CreateSender(client);
        var invalid = new Reply { Text = "no destination" };
        await Assert.ThrowsAsync<ArgumentNullException>(() => sender.SendMessageAsync(invalid).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sender.SendMessageAsync([TestMessages.ToGroup("first"), invalid]).AsTask());
        var data = new Reply(ReplyData.From("pending")) { Target = TestMessages.Group().Target };
        await Assert.ThrowsAsync<ArgumentNullException>(() => sender.SendMessageAsync(data).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sender.SendMessageAsync([TestMessages.ToGroup("first"), data]).AsTask());
        await sender.SendMessageAsync([]);
        await sender.DrainOnceAsync(false);
        Assert.Empty(client.Sent);
    }

    [Fact]
    public async Task CancellationBeforeEnqueueOrDrainDoesNotLosePendingWork() {
        var client = new RecordingPlatformClient(Platform.QQ);
        using var sender = CreateSender(client);
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendMessageAsync(TestMessages.ToGroup("skip"), cancelled).AsTask());
        await sender.SendMessageAsync(TestMessages.ToGroup("keep"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.DrainOnceAsync(false, cancelled).AsTask());
        await sender.DrainOnceAsync(false);
        Assert.Equal("keep", Assert.Single(client.Sent).Text);
    }

    [Fact]
    public async Task BusySenderPreventsReentryWithoutBlockingOtherInstances() {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new RecordingPlatformClient(Platform.QQ) {
            BeforeSend = reply => reply.Text == "one" ? new ValueTask(release.Task) : ValueTask.CompletedTask
        };
        var second = new RecordingPlatformClient(Platform.QQ);
        using var a = CreateSender(first);
        using var b = CreateSender(second);
        await a.SendMessageAsync([TestMessages.ToGroup("one"), TestMessages.ToGroup("two")]);
        await b.SendMessageAsync(TestMessages.ToGroup("other"));

        var pending = a.DrainOnceAsync(applyDelay: false);
        try {
            Assert.False(pending.IsCompleted);
            await a.DrainOnceAsync(applyDelay: false);
            await b.DrainOnceAsync(applyDelay: false);
            Assert.Empty(first.Sent);
            Assert.Equal("other", Assert.Single(second.Sent).Text);
        } finally {
            release.SetResult();
            await pending;
        }
        Assert.Equal(["one", "two"], first.Sent.Select(s => s.Text));
    }

    [Fact]
    public async Task ReceiverQueuesAreIndependentAndTimersCanBeStoppedRepeatedly() {
        _routing.Manager.Load(_routing.Bundle with { EventTable = [_routing.Bundle.EventTable.First(e => e.EventType == EventType.MessageReceived)] });
        using var a = new PostReceiver(_env, _routing.Events, _routing.Match, _routing.Executor, _logger);
        using var b = new PostReceiver(_env, _routing.Events, _routing.Match, _routing.Executor, _logger);
        using var sender = CreateSender();
        a.Start();
        a.Start();
        sender.Start();
        sender.Start();
        a.Stop();
        sender.Stop();
        a.Stop();
        sender.Stop();

        var first = TestMessages.Group();
        var second = TestMessages.Direct();
        a.Enqueue(first);
        b.Enqueue(second);
        await b.ProcessPendingAsync();
        Assert.Same(second.Target, Assert.Single(_routing.Sender.Sent).Target);
        await a.ProcessPendingAsync();
        Assert.Equal([second.Target, first.Target], _routing.Sender.Sent.Select(item => item.Target));
    }

    [Fact]
    public async Task RepliesRouteByExactConnectionAndRejectMismatchedPlatforms() {
        var first = new RecordingPlatformClient(Platform.QQ) { ConnectionId = "bot" };
        var second = new RecordingPlatformClient(Platform.QQ) { ConnectionId = "Bot" };
        using var sender = CreateSender(first, second);
        await sender.SendMessageAsync("one", TestMessages.Group("in", "Bot"));
        await sender.SendMessageAsync(TestMessages.ToGroup("two", "bot"));
        await sender.SendMessageAsync(new Reply { Target = new Target(Platform.Kook, "bot", "channel", "6"), Text = "wrong" });
        await sender.DrainOnceAsync(applyDelay: false);
        Assert.Equal("two", Assert.Single(first.Sent).Text);
        Assert.Equal("one", Assert.Single(second.Sent).Text);
        Assert.Equal(["Warn"], _diagnostics);
    }

    // 显式注册测试来源，避免改变扫描器夹具的模块与规则数量。
    private sealed class Probe {
        public List<string> Calls { get; } = [];

        public Reply Start() {
            Calls.Add("start");
            return new Reply { Text = "ready", Target = TestMessages.Direct().Target };
        }

        public Reply[] Forward(Message message) => [
            new Reply { Text = "default", QuoteId = message.Id },
            new Reply { Text = "override", Target = new Target(Platform.QQ, "B", "private", "88") }
        ];

        public string Twice(Message message) {
            Calls.Add(message.Text);
            return message.Text;
        }
        public void MessageReceived(Message message) => Calls.Add(message.ScopeChain.Current.Type.ToString());

        public ReplyData Send(Post post) {
            Calls.Add("reply");
            return ReplyData.Template("牌面{split}{draw:测试}");
        }

        public static ModuleBundle Bundle() {
            var type = typeof(Probe);
            var activator = DIModuleActivator.Default;
            EventType[] events = [EventType.Start, EventType.MessageReceived];
            var bindings = events
                .Select(e => new EventBinding(e, "probe", type, type.GetMethod(e.ToString())!, activator))
                .ToArray();
            var rule = new MessageRule("probe", type, type.GetMethod(nameof(Send))!, activator,
                1, ChatScope.Both, MessageMatchType.Exact, ["probe"]);
            return new ModuleBundle("probe", [rule], [], bindings, []);
        }
    }

    [Fact]
    public async Task ListenerAndCommandCanUseTheSameMethodAndExplicitTargetsWinPerReply() {
        var a = new RecordingPlatformClient(Platform.QQ) { ConnectionId = "A" };
        var b = new RecordingPlatformClient(Platform.QQ) { ConnectionId = "B" };
        using var sender = CreateSender(a, b);
        var probe = new Probe();
        using var provider = new ServiceCollection().AddSingleton(probe).BuildServiceProvider();
        var limits = new RenderLimits();
        var factory = provider.GetRequiredService<IServiceScopeFactory>();
        var texts = new ReplyTextStore(new DataCenter(_logger, _env), _env, _logger, limits);
        var renderer = new ReplyRenderer([], factory, limits, _logger, texts);
        var executor = new ModuleExecutor(factory, _logger, new ActionExecutor(sender), limits);
        var events = new EventManager(executor, _logger);
        var match = new MatchCenter(_logger);
        var manager = new ModuleManager(match, events, _routing.Timer, renderer, new ReplyNaming("RumDice.Module"), limits);
        var type = typeof(Probe);
        var method = type.GetMethod(nameof(Probe.Twice))!;
        var listener = new EventBinding(EventType.MessageReceived, "probe", type, method, DIModuleActivator.Default);
        var rule = new MessageRule("probe", type, method, DIModuleActivator.Default,
            1, ChatScope.Both, MessageMatchType.Exact, ["matched"]);
        var forward = rule with { Method = type.GetMethod(nameof(Probe.Forward))!, PatternTable = ["route"] };
        manager.Load(new ModuleBundle("probe", [rule, forward], [], [listener], []));
        using var receiver = new PostReceiver(_env, events, match, executor, _logger);
        await receiver.DispatchAsync(TestMessages.Group("matched", "A"));
        Assert.Equal(["matched", "matched"], probe.Calls);

        var input = TestMessages.Group("route", "A");
        await receiver.DispatchAsync(input);
        await sender.DrainOnceAsync(false);
        Assert.Equal(["matched", "matched", "route", "default"], a.Sent.Select(r => r.Text));
        Assert.All(a.Sent, r => Assert.Equal(input.Target, r.Target));
        Assert.Equal(input.Id, a.Sent.Last().QuoteId);
        Assert.Same(input.Link, a.Sent.Last().Link);
        Assert.Null(Assert.Single(b.Sent).Link);
        var other = Assert.Single(b.Sent);
        Assert.Equal("override", other.Text);
        Assert.Equal(new Target(Platform.QQ, "B", "private", "88"), other.Target);
    }

    [Fact]
    public async Task HostRoutesInboundEventsInOrderAndExpandsRepliesBeforePlatformDelivery() {
        string config = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"UserConfig":{"MaxThreadCount":1},"ServerConfig":{"QQbot":true,"QQAppId":"1234567","KOOKbot":true}}""");
        string deck = Directory.CreateDirectory(Path.Combine(_temp.Root, "File", "Deck")).FullName;
        File.WriteAllText(Path.Combine(deck, "AllDeck.json"), """{"fileType":"Deck","table":{"测试":["愚者"]}}""");
        var probe = new Probe();
        var qq = new RecordingPlatformClient(Platform.QQ);
        var kook = new RecordingPlatformClient(Platform.Kook);
        using var host = Startup.BuildHost(LaunchConfiguration.Load(config, run: false), _temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(qq);
            services.AddSingleton<IPlatformClient>(kook);
            services.AddSingleton(probe);
            services.AddSingleton(Probe.Bundle());
        });
        var receiver = host.Services.GetRequiredService<PostReceiver>();
        var sender = host.Services.GetRequiredService<MessageSender>();
        await host.StartAsync();
        // 保留宿主接好的真实回调，测试手动驱动队列，避免与定时器竞速。
        receiver.Stop();
        sender.Stop();
        Assert.Empty(qq.Sent);
        qq.OnReceived!(TestMessages.Direct("probe"));
        kook.OnReceived!(new Message(new Connection("kook", Platform.Kook, "100"), DateTimeOffset.UtcNow,
            "source", new Sender("1", "user"), ScopeChain.Single(new Scope(ScopeType.Channel, "22")),
            "probe", "channel", "22"));
        await receiver.ProcessPendingAsync();
        await sender.DrainOnceAsync(applyDelay: false);
        await host.StopAsync();

        Assert.Equal(["start", "Direct", "reply", "Channel", "reply"], probe.Calls);
        Assert.Equal(["ready", "牌面", "愚者"], qq.Sent.Select(reply => reply.Text));
        Assert.All(qq.Sent, reply => Assert.Equal(TestMessages.Direct().Target, reply.Target));
        Assert.Equal(["牌面", "愚者"], kook.Sent.Select(reply => reply.Text));
        Assert.All(kook.Sent, reply => Assert.Equal(new Target(Platform.Kook, "kook", "channel", "22"), reply.Target));
    }
}
