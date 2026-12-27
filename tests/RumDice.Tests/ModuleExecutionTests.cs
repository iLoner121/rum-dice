using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class ModuleExecutionTests : IDisposable {
    private sealed class State {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Calls { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public IOException Failure { get; } = new("module failure");
    }

    private sealed record UnknownAction : BotAction;

    private sealed class Probe(State state) : IAsyncDisposable {
        private async Task Wait(string name, CancellationToken token) {
            state.Tokens.Add(token);
            state.Calls.Add(name);
            state.Entered.TrySetResult();
            await state.Release.Task.WaitAsync(token);
            state.Calls.Add("completed");
        }

        public async Task<ReplyData> Group(Message post, CancellationToken token) {
            await Wait("group", token);
            return ReplyData.From(("text", post.Text)).WithTemplate("result", "{text}{split}reply");
        }

        public async ValueTask<IReadOnlyList<Reply>> Private(Message post, CancellationToken token) {
            await Wait("private", token);
            return [new Reply { Text = post.Text }, new Reply { Text = "reply" }];
        }

        public async Task<Reply> ListenerReply(Message message, CancellationToken token) {
            await Wait("listener", token);
            return new Reply { Text = message.ScopeChain.Current.Id };
        }

        public async ValueTask<ReplyData> Expand(string expression, CancellationToken token) {
            await Wait("expand", token);
            return ReplyData.Template("service:x{split}reply");
        }

        public Reply[] Templates(Message message) {
            var reply = new Reply(ReplyData.Template("{service:x}"));
            return message.Text == "batch" ? [new Reply("first"), reply] : [reply];
        }

        public async Task<string> IgnoreCancellation() {
            state.Calls.Add("entered");
            await state.Release.Task;
            return "late reply";
        }

        public async Task IgnoreStartCancellation() {
            await IgnoreCancellation();
        }

        public async Task FailStart() {
            await Task.Yield();
            throw state.Failure;
        }

        public Task Start(CancellationToken token) => Wait("start", token);
        public ValueTask Tick(CancellationToken token) => new(Wait("tick", token));
        public Task Next(CancellationToken token) => Wait("next", token);
        public string Text() => "no source";
        public Reply[] MissingTarget() => [TestMessages.ToGroup("first"), new Reply { Text = "missing" }];
        public async Task<BotAction> ScheduledSend(CancellationToken token) {
            await Wait("scheduled", token);
            return TestMessages.ToGroup("morning");
        }

        public ValueTask<BotAction[]> ScheduledBatch() =>
            new([TestMessages.ToGroup("first"), TestMessages.ToGroup("second")]);

        public UnknownAction[] Unsupported() => [new UnknownAction()];
        public BotAction[] Mixed() => [TestMessages.ToGroup("skip"), new UnknownAction()];
        public void Fail() => throw state.Failure;
        public Task NullTask() => null!;
        public Task<string> NullResultTask() => null!;

        public async Task<string> FailAsync() {
            await Task.Yield();
            throw state.Failure;
        }

        public async ValueTask FailTick() {
            await Task.Yield();
            throw state.Failure;
        }

        public async ValueTask DisposeAsync() {
            await Task.Yield();
            state.Calls.Add("disposed");
            state.Disposed.TrySetResult();
        }
    }

    private readonly TemporaryDirectory _temp = new();
    private readonly State _state = new();
    private readonly RecordingPlatformClient _client = new(Platform.QQ);
    private readonly List<(Exception Error, string Message)> _errors = [];
    private readonly ServiceProvider _provider;
    private readonly MatchCenter _match;
    private readonly ModuleExecutor _executor;
    private readonly EventManager _events;
    private readonly MessageSender _sender;
    private readonly ReplyRenderer _renderer;
    private readonly ModuleManager _manager;
    private readonly RumTimer _timer;

    public ModuleExecutionTests() {
        var logger = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (method.Name == "Error")
                _errors.Add(((Exception)args![0]!, (string)args[1]!));
            return null;
        });
        _provider = new ServiceCollection()
            .AddSingleton(_state)
            .AddScoped<Probe>()
            .BuildServiceProvider(validateScopes: true);
        var limits = new RenderLimits();
        var naming = new ReplyNaming("RumDice.Module");
        var factory = _provider.GetRequiredService<IServiceScopeFactory>();
        Assert.True(RuntimeEnv.TryCreate(_temp.Root, new AppSetting(), out var env, out _));
        var texts = new ReplyTextStore(new DataCenter(logger, env!), env!, logger, limits);
        _renderer = new ReplyRenderer([], factory, limits, logger, texts);
        var match = new MatchCenter(logger);
        _sender = new MessageSender(env!, [_client], logger);
        _match = match;
        _executor = new ModuleExecutor(factory, logger, new ActionExecutor(_sender), limits);
        _events = new EventManager(_executor, logger);
        _timer = new RumTimer(_executor, logger, naming, limits, _renderer);
        _manager = new ModuleManager(match, _events, _timer, _renderer, naming, limits);
    }

    public void Dispose() {
        _timer.Dispose();
        _sender.Dispose();
        _provider.Dispose();
        _temp.Dispose();
    }

    private static readonly Type Module = typeof(Probe);
    private static MethodInfo Method(string name) => Module.GetMethod(name)!;

    private static EventBinding Listener(EventType type, string name) =>
        new(type, "test", Module, Method(name), DIModuleActivator.Default);

    private static TimerRule Schedule(string name) =>
        new("test", Module, Method(name), false, 1, null, 1, DIModuleActivator.Default);

    private static InlineRule Inner(string name) =>
        new("service:", "test", Module, Method(name), DIModuleActivator.Default);

    private static MessageRule Rule(string name, ChatScope scope) =>
        new("test", Module, Method(name), DIModuleActivator.Default, 1, scope, MessageMatchType.Exact, ["command"]);

    private static readonly ModuleBundle Bundle = new("test",
        [Rule("Group", ChatScope.Group), Rule("Private", ChatScope.Private) with { Priority = 2 },
            Rule("Templates", ChatScope.Both) with { PatternTable = ["batch", "expand"] }],
        [Inner("Expand")],
        [Listener(EventType.MessageReceived, "ListenerReply"), Listener(EventType.Start, "Start")],
        [Schedule("Tick"), Schedule("Next")]);

    private ValueTask Dispatch(string entry, CancellationToken token) => entry switch {
        "group" => _match.HandleMessageAsync(TestMessages.Group("command"), _executor, token),
        "private" => _match.HandleMessageAsync(TestMessages.Direct("command"), _executor, token),
        "listener" => _events.HandleEvent(EventType.MessageReceived, TestMessages.Group(), token),
        "start" => _events.HandleEvent(EventType.Start, cancellationToken: token),
        "expand" or "batch" => _match.HandleMessageAsync(TestMessages.Direct(entry), _executor, token),
        "timer" => _timer.RunDueAsync(DateTimeOffset.Now.AddMinutes(1), token),
        _ => throw new ArgumentException(entry)
    };

    [Theory]
    [InlineData("group", "group", "command|reply")]
    [InlineData("private", "private", "command|reply")]
    [InlineData("listener", "listener", "42")]
    [InlineData("start", "start", "")]
    [InlineData("expand", "expand", "service:x|reply")]
    [InlineData("batch", "expand", "first|service:x|reply")]
    [InlineData("timer", "tick", "")]
    public async Task AwaitedHandlersKeepScopesAliveUntilCompletionAndEnqueueInOrder(
        string entry, string firstCall, string expected) {
        using var cancellation = new CancellationTokenSource();
        _manager.Load(Bundle);
        var pending = Dispatch(entry, cancellation.Token);
        Assert.False(pending.IsCompleted);
        Assert.Equal([firstCall], _state.Calls);
        if (entry is "batch" or "expand")
            Assert.True(Assert.Single(_state.Tokens).CanBeCanceled);
        else
            Assert.Equal(cancellation.Token, Assert.Single(_state.Tokens));
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);

        _state.Release.SetResult();
        await pending;
        if (entry == "timer")
            Assert.Equal(["tick", "completed", "disposed", "next", "completed", "disposed"], _state.Calls);
        else if (entry is "batch" or "expand")
            Assert.Equal([firstCall, "completed", "disposed", "disposed"], _state.Calls);
        else
            Assert.Equal([firstCall, "completed", "disposed"], _state.Calls);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Equal(expected, string.Join('|', _client.Sent.Select(s => s.Text)));
        if (entry == "group")
            Assert.All(_client.Sent, reply => Assert.Equal(TestMessages.Group().Target, reply.Target));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task PreCancelledEmptyRequestsStillReportCancellation() {
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _events.HandleEvent(EventType.Start, cancellationToken: token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _match.HandleMessageAsync(TestMessages.Group("unmatched"), _executor, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _sender.SendMessageAsync([], token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _sender.SendMessageAsync("reply", TestMessages.Group(), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _renderer.ExpandAsync("", token));
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData("group")]
    [InlineData("start")]
    [InlineData("expand")]
    [InlineData("batch")]
    [InlineData("timer")]
    public async Task PreCancelledDispatchDoesNotActivateModules(string entry) {
        _manager.Load(Bundle);
        var token = new CancellationToken(canceled: true);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Dispatch(entry, token));
        Assert.Equal(token, error.CancellationToken);
        Assert.Empty(_state.Calls);
        Assert.Empty(_errors);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("group")]
    [InlineData("batch")]
    public async Task CancellationStopsLateRepliesAndRemainingListenersEvenWhenModuleIgnoresToken(string entry) {
        using var cancellation = new CancellationTokenSource();
        _manager.Load(Bundle with {
            MessageRuleTable = [Rule("IgnoreCancellation", ChatScope.Group), Bundle.MessageRuleTable.Last()],
            EventTable = [Listener(EventType.Start, "IgnoreStartCancellation"), Listener(EventType.Start, "Start")],
            InlineTable = [Inner("IgnoreCancellation")]
        });
        var pending = Dispatch(entry, cancellation.Token);
        Assert.Equal(["entered"], _state.Calls);
        cancellation.Cancel();
        _state.Release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(entry == "batch" ? ["entered", "disposed", "disposed"] : new[] { "entered", "disposed" }, _state.Calls);
        Assert.Empty(_errors);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);
    }

    [Theory]
    [InlineData("group")]
    [InlineData("private")]
    [InlineData("start")]
    [InlineData("batch")]
    [InlineData("timer")]
    public async Task CancellationDuringExecutionDisposesScopeAndSkipsRepliesWithoutLoggingFailure(string entry) {
        using var cancellation = new CancellationTokenSource();
        _manager.Load(Bundle);
        var pending = Dispatch(entry, cancellation.Token);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal("disposed", _state.Calls.Last());
        Assert.Single(_state.Tokens);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppingStartupDoesNotCancelOrWaitForListener(bool stopHost) {
        using var cancellation = new CancellationTokenSource();
        var path = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        using var host = Startup.BuildHost(LaunchConfiguration.Load(path, run: false), _temp.Root, services => {
            services.AddSingleton(_state);
            services.AddScoped<Probe>();
            services.AddSingleton(new ModuleBundle("startup", [], [], [Listener(EventType.Start, "Start")], []));
        });
        var initializer = host.Services.GetServices<IHostedService>().OfType<Initializer>().Single();
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        try {
            var startup = initializer.StartAsync(cancellation.Token);
            await _state.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(startup.IsCompleted);
            var listenerToken = Assert.Single(_state.Tokens);
            Assert.False(listenerToken.CanBeCanceled);
            if (stopHost)
                await initializer.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            else
                cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(_state.Disposed.Task.IsCompleted);
            Assert.Equal(!stopHost, cancellation.IsCancellationRequested);
            Assert.Equal(["start"], _state.Calls);
            _state.Release.TrySetResult();
            await _state.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["start", "completed", "disposed"], _state.Calls);
        } finally {
            _state.Release.TrySetResult();
            await initializer.StopAsync(default);
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }
    }

    [Fact]
    public async Task TimerShutdownStopsFutureTicksWithoutCancellingActiveHandler() {
        _manager.Load(Bundle);
        var tick = _timer.RunDueAsync(DateTimeOffset.Now.AddMinutes(1)).AsTask();
        await _state.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _timer.Dispose();
        Assert.False(tick.IsCompleted);
        Assert.False(Assert.Single(_state.Tokens).CanBeCanceled);
        _state.Release.TrySetResult();
        await tick.WaitAsync(TimeSpan.FromSeconds(5));
        await _timer.RunDueAsync(DateTimeOffset.Now.AddMinutes(2));
        Assert.Equal(["tick", "completed", "disposed"], _state.Calls);
    }

    [Fact]
    public async Task LogsContainOriginalBusinessExceptionsAndMethodsEvenAfterSuspension() {
        _manager.Load(Bundle with {
            MessageRuleTable = [Rule("Fail", ChatScope.Both)],
            EventTable = [Listener(EventType.Start, "FailStart")],
            InlineTable = [Inner("FailAsync")],
            TimerTable = [Schedule("FailTick")]
        });

        await Dispatch("group", default);
        CheckFailure("Fail");
        await Dispatch("start", default);
        CheckFailure("FailStart");
        Assert.Equal("a{service:x}b", Assert.Single(await _renderer.ExpandAsync("a{service:x}b", default)));
        var failure = Assert.Single(_errors);
        Assert.DoesNotContain(_state.Failure.Message, failure.Error.ToString());
        Assert.Contains("FailAsync", failure.Message);
        _errors.Clear();
        await Dispatch("timer", default);
        CheckFailure("FailTick");
        Assert.Equal(4, _state.Calls.Count(c => c == "disposed"));

        void CheckFailure(string name) {
            var (error, message) = Assert.Single(_errors);
            Assert.Same(_state.Failure, error);
            Assert.Contains(name, error.StackTrace);
            Assert.Contains($"{Module.FullName}.{name}", message);
            _errors.Clear();
        }
    }

    [Fact]
    public async Task InvalidRuntimeInputsAndMissingReplySourceAreDiagnosedWithoutSending() {
        Assert.Throws<InvalidOperationException>(() => _manager.Load(Bundle with {
            EventTable = [Listener(EventType.Start, "Text")]
        }));
        _manager.Load(Bundle with {
            MessageRuleTable = [Rule("NullResultTask", ChatScope.Both)],
            InlineTable = [Inner("NullResultTask")],
            TimerTable = [Schedule("NullTask")]
        });
        await Dispatch("group", default);
        await Assert.ThrowsAsync<ArgumentException>(() => _events.HandleEvent(EventType.MessageReceived).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => _events.HandleEvent(EventType.Start, TestMessages.Group()).AsTask());
        Assert.Equal("{service:x}", Assert.Single(await _renderer.ExpandAsync("{service:x}", default)));
        await Dispatch("timer", default);
        Assert.Equal(3, _errors.Count);
        Assert.Equal(2, _errors.Count(item => item.Error.Message.Contains("null Task")));
        Assert.Single(_errors, item => item.Error is RenderException);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);
    }

    [Fact]
    public async Task StartupBatchWithoutExplicitTargetsNeverPartiallyEnqueues() {
        _manager.Load(Bundle with { EventTable = [Listener(EventType.Start, "MissingTarget")] });
        await Dispatch("start", default);
        Assert.Contains("指定目标", Assert.Single(_errors).Error.Message);
        await _sender.DrainOnceAsync(false);
        Assert.Empty(_client.Sent);
    }

    [Fact]
    public async Task SchedulesCanReturnExplicitActionsAndShareAMethodWithStartup() {
        _manager.Load(Bundle with {
            TimerTable = [Schedule("ScheduledSend"), Schedule("ScheduledBatch")],
            EventTable = [Listener(EventType.Start, "ScheduledBatch")]
        });
        await Dispatch("start", default);
        var pending = Dispatch("timer", default);
        Assert.False(pending.IsCompleted);
        _state.Release.SetResult();
        await pending;
        await _sender.DrainOnceAsync(false);
        Assert.Equal(["first", "second", "morning", "first", "second"], _client.Sent.Select(reply => reply.Text));
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData("MissingTarget", typeof(InvalidOperationException))]
    [InlineData("Unsupported", typeof(NotSupportedException))]
    [InlineData("Mixed", typeof(NotSupportedException))]
    public async Task InvalidActionBatchesFailBeforeEnqueueAndDoNotBlockNextSchedule(string method, Type error) {
        _manager.Load(Bundle with { TimerTable = [Schedule(method), Schedule("ScheduledBatch")] });
        await Dispatch("timer", default);
        Assert.IsType(error, Assert.Single(_errors).Error);
        await _sender.DrainOnceAsync(false);
        Assert.Equal(["first", "second"], _client.Sent.Select(reply => reply.Text));
    }

    [Fact]
    public async Task AsynchronousListenerCompletesBeforeMatchingTheSameMessage() {
        _manager.Load(Bundle);
        var logger = InterfaceStub.Create<IRumLogger>((_, _) => null);
        Assert.True(RuntimeEnv.TryCreate(_temp.Root, new AppSetting(), out var env, out _));
        using var receiver = new PostReceiver(env!, _events, _match, _executor, logger);
        var pending = receiver.DispatchAsync(TestMessages.Group("command"));
        Assert.Equal(["listener"], _state.Calls);
        _state.Release.SetResult();
        await pending;
        Assert.Equal(["listener", "completed", "disposed", "group", "completed", "disposed"], _state.Calls);
        await _sender.DrainOnceAsync(false);
        Assert.Equal(["42", "command", "reply"], _client.Sent.Select(reply => reply.Text));
    }
}
