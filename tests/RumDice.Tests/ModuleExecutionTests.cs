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
        public List<string> Calls { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public IOException Failure { get; } = new("module failure");
    }

    private sealed class Probe(State state) : IAsyncDisposable {
        private async Task Wait(string name, CancellationToken token) {
            state.Tokens.Add(token);
            state.Calls.Add(name);
            state.Entered.TrySetResult();
            await state.Release.Task.WaitAsync(token);
            state.Calls.Add("completed");
        }

        public async Task<string> Group(GroupMsg post, CancellationToken token) {
            await Wait("group", token);
            return post.Msg + "{split}reply";
        }

        public async ValueTask<IReadOnlyList<Send>> Private(PrivateMsg post, CancellationToken token) {
            await Wait("private", token);
            return [new OneBotSend { Msg = post.Msg }, new OneBotSend { Msg = "reply" }];
        }

        public async Task<OneBotSend> Recall(GroupRecallNotice notice, CancellationToken token) {
            await Wait("recall", token);
            return new OneBotSend { Msg = notice.GroupID.ToString() };
        }

        public async ValueTask<string> Expand(string expression, CancellationToken token) {
            await Wait("expand", token);
            return expression + "{split}reply";
        }

        public async Task<string> IgnoreCancellation() {
            state.Calls.Add("entered");
            await state.Release.Task;
            return "late reply";
        }

        public Task Start(CancellationToken token) => Wait("start", token);
        public ValueTask Tick(Post post, CancellationToken token) => new(Wait(post.GetType().Name, token));
        public Task Next(CancellationToken token) => Wait("next", token);
        public string Text() => "no source";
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
        }
    }

    private readonly TemporaryDirectory _temp = new();
    private readonly State _state = new();
    private readonly RecordingPlatformClient _client = new(BotType.QQbot);
    private readonly List<(Exception Error, string Message)> _errors = [];
    private readonly ServiceProvider _provider;
    private readonly EventManager _events;
    private readonly MessageSender _sender;
    private readonly MessageProcessor _processor;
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
        var factory = _provider.GetRequiredService<IServiceScopeFactory>();
        Assert.True(RuntimeEnv.TryCreate(_temp.Root, new AppSetting(), out var env, out _));
        var match = new MatchCenter(logger);
        _processor = new MessageProcessor(match, factory, logger);
        _sender = new MessageSender(env!, _processor, [_client], logger);
        _events = new EventManager(match, factory, logger, _sender);
        _timer = new RumTimer(factory, logger);
        _manager = new ModuleManager(match, _events, _timer);
    }

    public void Dispose() {
        _timer.Dispose();
        _sender.Dispose();
        _provider.Dispose();
        _temp.Dispose();
    }

    private static readonly Type Module = typeof(Probe);
    private static MethodInfo Method(string name) => Module.GetMethod(name)!;

    private static EventBinding Listener(AllType type, string name) =>
        new(type, "test", Module, Method(name), DIModuleActivator.Default);

    private static TimerRule Schedule(string name) =>
        new("test", Module, Method(name), false, 1, null, 1, DIModuleActivator.Default);

    private static InnerServiceRule Inner(string name) =>
        new("service", "test", Module, Method(name), DIModuleActivator.Default);

    private static MessageRule Rule(string name, ChatScope scope) =>
        new("test", Module, Method(name), DIModuleActivator.Default, 1, scope, MessageMatchType.Exact, ["command"]);

    private static readonly ModuleBundle Bundle = new("test",
        [Rule("Group", ChatScope.Group), Rule("Private", ChatScope.Private) with { Priority = 2 }],
        [Inner("Expand")],
        [Listener(AllType.GroupRecall, "Recall"), Listener(AllType.Start, "Start")],
        [Schedule("Tick"), Schedule("Next")]);

    private ValueTask Dispatch(string entry, CancellationToken token) => entry switch {
        "group" => _events.HandleGroupMessage(new GroupMsg {
            MsgType = MsgType.Group, BotType = BotType.QQbot, GroupID = 42, Msg = "command"
        }, token),
        "private" => _events.HandlePrivateMessage(new PrivateMsg { Msg = "command" }, token),
        "recall" => _events.HandleEvent(AllType.GroupRecall, new GroupRecallNotice { GroupID = 42 }, token),
        "start" => _events.HandleEvent(AllType.Start, cancellationToken: token),
        "expand" => _sender.SendMessageAsync(new OneBotSend { Msg = "{service:x}" }, token),
        "batch" => _sender.SendMessageAsync([new OneBotSend { Msg = "first" }, new OneBotSend { Msg = "{service:x}" }], token),
        "timer" => _timer.RunDueAsync(DateTimeOffset.Now.AddMinutes(1), token),
        _ => throw new ArgumentException(entry)
    };

    [Theory]
    [InlineData("group", "group", "command|reply")]
    [InlineData("private", "private", "command|reply")]
    [InlineData("recall", "recall", "42")]
    [InlineData("start", "start", "")]
    [InlineData("expand", "expand", "service:x|reply")]
    [InlineData("batch", "expand", "first|service:x|reply")]
    [InlineData("timer", "Post", "")]
    public async Task AwaitedHandlersKeepScopesAliveUntilCompletionAndEnqueueInOrder(
        string entry, string firstCall, string expected) {
        using var cancellation = new CancellationTokenSource();
        _manager.Load(Bundle);
        var pending = Dispatch(entry, cancellation.Token);
        Assert.False(pending.IsCompleted);
        Assert.Equal([firstCall], _state.Calls);
        Assert.Equal(cancellation.Token, Assert.Single(_state.Tokens));
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);

        _state.Release.SetResult();
        await pending;
        if (entry == "timer")
            Assert.Equal(["Post", "completed", "disposed", "next", "completed", "disposed"], _state.Calls);
        else
            Assert.Equal([firstCall, "completed", "disposed"], _state.Calls);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Equal(expected, string.Join('|', _client.Sent.Select(s => s.Msg)));
        if (entry == "group")
            Assert.All(_client.Sent, send => Assert.Equal(42, send.GroupID));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task PreCancelledEmptyRequestsStillReportCancellation() {
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _events.HandleEvent(AllType.Start, cancellationToken: token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _events.HandleGroupMessage(new GroupMsg { Msg = "unmatched" }, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _sender.SendMessageAsync([], token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _sender.SendMessageAsync("reply", new Post(), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _processor.ProcessAsync([], token));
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
            MessageRuleTable = [Rule("IgnoreCancellation", ChatScope.Group)],
            EventTable = [Listener(AllType.Start, "IgnoreCancellation"), Listener(AllType.Start, "Start")],
            InnerServiceTable = [Inner("IgnoreCancellation")]
        });
        var pending = Dispatch(entry, cancellation.Token);
        Assert.Equal(["entered"], _state.Calls);
        cancellation.Cancel();
        _state.Release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(["entered", "disposed"], _state.Calls);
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

    [Fact]
    public async Task InitializerWaitsForStartupListenerAndForwardsHostCancellation() {
        using var cancellation = new CancellationTokenSource();
        var path = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        using var host = Startup.BuildHost(LaunchConfiguration.Load(path, run: false), _temp.Root, services => {
            services.AddSingleton(_state);
            services.AddScoped<Probe>();
            services.AddSingleton(new ModuleBundle("startup", [], [], [Listener(AllType.Start, "Start")], []));
        });
        var initializer = host.Services.GetServices<IHostedService>().OfType<Initializer>().Single();
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        try {
            var startup = initializer.StartAsync(cancellation.Token);
            await _state.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(startup.IsCompleted);
            Assert.Equal(cancellation.Token, Assert.Single(_state.Tokens));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup);
            Assert.Equal(["start", "disposed"], _state.Calls);
        } finally {
            _state.Release.TrySetResult();
            await initializer.StopAsync(default);
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }
    }

    [Fact]
    public async Task LogsContainOriginalBusinessExceptionsAndMethodsEvenAfterSuspension() {
        _manager.Load(Bundle with {
            MessageRuleTable = [Rule("Fail", ChatScope.Both)],
            EventTable = [Listener(AllType.Start, "FailAsync")],
            InnerServiceTable = [Inner("FailAsync")],
            TimerTable = [Schedule("FailTick")]
        });

        await Dispatch("group", default);
        CheckFailure("Fail");
        await Dispatch("start", default);
        CheckFailure("FailAsync");
        Assert.Equal("ab", await _processor.ExpandAsync("a{service}b"));
        CheckFailure("FailAsync");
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
        _manager.Load(Bundle with {
            MessageRuleTable = [Rule("NullResultTask", ChatScope.Both)],
            EventTable = [Listener(AllType.GroupRecall, "Recall"), Listener(AllType.Start, "Text")],
            InnerServiceTable = [Inner("NullResultTask")],
            TimerTable = [Schedule("NullTask")]
        });
        await Dispatch("group", default);
        await Dispatch("start", default);
        await _events.HandleEvent(AllType.GroupRecall, new FriendRecallNotice());
        await _events.HandleEvent(AllType.GroupRecall);
        Assert.Equal("", await _processor.ExpandAsync("{service}"));
        await Dispatch("timer", default);
        Assert.Equal(6, _errors.Count);
        Assert.All(_errors, item => Assert.IsType<InvalidOperationException>(item.Error));
        Assert.Contains("null Task", _errors[0].Error.Message);
        Assert.Contains("消息来源", _errors[1].Error.Message);
        Assert.Contains("GroupRecallNotice", _errors[2].Error.Message);
        Assert.Contains("FriendRecallNotice", _errors[2].Error.Message);
        Assert.Contains("null", _errors[3].Error.Message);
        Assert.Contains("null Task", _errors[4].Error.Message);
        Assert.Contains("null Task", _errors[5].Error.Message);
        await _sender.DrainOnceAsync(applyDelay: false);
        Assert.Empty(_client.Sent);
    }
}
