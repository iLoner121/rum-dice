using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RumDice.Core.Startup;
using System.Collections.Concurrent;
using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class ShutdownTests {
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static RuntimeEnv EnvironmentForTest() => RuntimeEnv.Create(AppContext.BaseDirectory, new AppSetting());
    private readonly ConcurrentQueue<string> _logs = new();
    private IRumLogger Logger => InterfaceStub.Create<IRumLogger>((_, args) => {
        _logs.Enqueue((string)args![1]!);
        return null;
    });

    private sealed class Session(IRumLogger logger, Platform platform = Platform.Kook) : PlatformSession(EnvironmentForTest(), logger, _ => (true, "test")) {
        public override Platform Platform => platform;
        public void Fault() => Fail("injected");
        public override bool IsEnabled => true;
        public readonly TaskCompletionSource Enter = Signal(), Release = Signal(), Closing = Signal(), AllowClose = Signal();
        public CancellationToken ConnectionToken;
        public int Closes;

        protected override async Task ConnectAsync(CancellationToken token) {
            ConnectionToken = token;
            Enter.TrySetResult();
            await Release.Task;
        }

        protected override Task CloseAsync() {
            Interlocked.Increment(ref Closes);
            Closing.TrySetResult();
            return AllowClose.Task;
        }

        protected override Task<SendResult> SendCoreAsync(Reply reply, string account, Action markDispatching, CancellationToken token) =>
            Task.FromResult(SendResult.Sent("test"));
    }

    [Fact]
    public async Task CancelledWaitDoesNotSkipCloseAndParallelStopsJoinTheSameCleanup() {
        var session = new Session(Logger);
        await session.StartAsync(_ => { });
        await session.Enter.Task.WaitAsync(Timeout);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync(_ => { }).AsTask());
        using var stop = new CancellationTokenSource();
        var pending = session.StopAsync(stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
        Assert.True(session.ConnectionToken.IsCancellationRequested);
        session.Release.SetResult();
        await session.Closing.Task.WaitAsync(Timeout);
        var repeat = session.StopAsync(default);
        Assert.False(repeat.IsCompleted);
        session.AllowClose.SetResult();
        await repeat.WaitAsync(Timeout);
        await session.StopAsync(default);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task CancelDuringConnectShutsDownWithoutAnotherStopRequest() {
        var session = new Session(Logger);
        using var source = new CancellationTokenSource();
        await session.StartAsync(_ => { }, source.Token);
        await session.Enter.Task.WaitAsync(Timeout);
        source.Cancel();
        Assert.True(session.ConnectionToken.IsCancellationRequested);
        session.Release.SetResult();
        await session.Closing.Task.WaitAsync(Timeout);
        session.AllowClose.SetResult();
        await session.StopAsync(default).WaitAsync(Timeout);
        Assert.Equal(1, session.Closes);
    }

    [Fact]
    public async Task PartialFailureKeepsHostRunningAndShutdownDeadlineDoesNotAbandonCleanup() {
        using var temp = new TemporaryDirectory();
        string config = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        var first = new Session(Logger, Platform.QQ);
        var second = new Session(Logger);
        using var host = Startup.BuildHost(LaunchConfiguration.Load(config, false), temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(first);
            services.AddSingleton<IPlatformClient>(second);
            services.AddSingleton(Logger);
        });
        var initializer = host.Services.GetServices<IHostedService>().OfType<Initializer>().Single();
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var stopped = Signal();
        using var registration = lifetime.ApplicationStopping.Register(() => stopped.TrySetResult());
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        try {
            await initializer.StartAsync(default).WaitAsync(TimeSpan.FromSeconds(10));
            await Task.WhenAll(first.Enter.Task, second.Enter.Task).WaitAsync(Timeout);
            first.Fault();
            Assert.False(stopped.Task.IsCompleted);
            second.Fault();
            await stopped.Task.WaitAsync(Timeout);
            Assert.True(initializer.AllPlatformsFailed);
            await initializer.StopAsync(new CancellationToken(true)).WaitAsync(Timeout);
            Assert.True(first.ConnectionToken.IsCancellationRequested);
            Assert.True(second.ConnectionToken.IsCancellationRequested);
            Assert.Contains(_logs, m => m.Contains("未完成清理"));
            var timer = Assert.IsType<RumTimer>(host.Services.GetRequiredService<IRumTimer>());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => timer.StartTimer().AsTask());
        } finally {
            first.Release.TrySetResult();
            second.Release.TrySetResult();
            first.AllowClose.TrySetResult();
            second.AllowClose.TrySetResult();
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }
        await Task.WhenAll(first.StopAsync(default), second.StopAsync(default)).WaitAsync(Timeout);
        Assert.Equal(1, first.Closes);
        Assert.Equal(1, second.Closes);
    }

    private sealed class Handler : IModuleActivator {
        public readonly TaskCompletionSource Enter = Signal();
        public readonly TaskCompletionSource Release = Signal();
        public readonly TaskCompletionSource Finished = Signal();
        public CancellationToken Received;
        public int Calls;
        public object Resolve(IServiceProvider provider, Type type) => this;

        public async Task Handle(CancellationToken token) {
            Calls++;
            Received = token;
            Enter.TrySetResult();
            await Release.Task.WaitAsync(token);
            Finished.TrySetResult();
        }
    }

    [Fact]
    public async Task ReceiverDropsPendingAndLateEventsAndCancelsActiveHandler() {
        using var f = new RoutingFixture();
        using var receiver = new PostReceiver(EnvironmentForTest(), f.Events, f.Match, f.Executor, Logger);
        var handler = new Handler();
        var type = typeof(Handler);
        f.Manager.Load(f.Source("probe", new MessageRule("probe", type, type.GetMethod("Handle")!, handler,
            1, ChatScope.Both, MessageMatchType.Exact, ["hold"])), handler);
        receiver.Enqueue(TestMessages.Group("hold"));
        var pending = receiver.ProcessPendingAsync();
        await handler.Enter.Task.WaitAsync(Timeout);
        receiver.Enqueue(TestMessages.Group("hold"));
        await receiver.ShutdownAsync().WaitAsync(Timeout);
        await pending.WaitAsync(Timeout);
        Assert.True(handler.Received.IsCancellationRequested);
        Assert.False(handler.Finished.Task.IsCompleted);
        receiver.Enqueue(TestMessages.Group("hold"));
        await receiver.ProcessPendingAsync();
        Assert.Equal(1, handler.Calls);
        Assert.Contains(_logs, m => m.Contains("未处理 1"));

        Assert.Empty(f.Messages);
    }

    private sealed class DispatchProbe : IModuleActivator {
        public readonly ConcurrentQueue<string> Calls = new();
        public readonly TaskCompletionSource First = Signal(), Second = Signal(), Third = Signal();
        public readonly TaskCompletionSource ReleaseFirst = Signal(), ReleaseSecond = Signal();
        public CancellationToken FirstToken;
        public object Resolve(IServiceProvider provider, Type type) => this;

        public async Task Handle(Message message, CancellationToken token) {
            Calls.Enqueue(message.Text);
            switch (message.Text) {
                case "sync":
                    First.TrySetResult();
                    ReleaseFirst.Task.Wait(token);
                    break;
                case "first":
                    FirstToken = token;
                    First.TrySetResult();
                    await ReleaseFirst.Task;
                    break;
                case "second":
                    Second.TrySetResult();
                    await ReleaseSecond.Task;
                    break;
                case "third":
                    Third.TrySetResult();
                    break;
                case "fail":
                    await Task.Yield();
                    throw new InvalidOperationException("dispatch probe failure");
            }
        }
    }

    private PostReceiver CreateReceiver(RoutingFixture f, DispatchProbe probe) {
        var env = EnvironmentForTest();
        env.Setting.UserConfig.MaxThreadCount = 2;
        var type = typeof(DispatchProbe);
        f.Manager.Load(f.Source("probe", new MessageRule("probe", type, type.GetMethod("Handle")!, probe,
            1, ChatScope.Both, MessageMatchType.Exact, ["first", "second", "third", "fail", "last", "sync"])), probe);
        return new PostReceiver(env, f.Events, f.Match, f.Executor, Logger);
    }

    [Fact]
    public async Task SynchronousHandlerDoesNotBlockAnotherSession() {
        using var f = new RoutingFixture();
        var probe = new DispatchProbe();
        using var receiver = CreateReceiver(f, probe);
        receiver.Enqueue(TestMessages.Group("sync"));
        var pending = Task.Run(receiver.ProcessPendingAsync);
        try {
            await probe.First.Task.WaitAsync(Timeout);
            receiver.Enqueue(TestMessages.Direct("third"));
            var next = Task.Run(receiver.ProcessPendingAsync);
            await probe.Third.Task.WaitAsync(Timeout);
            Assert.False(pending.IsCompleted);
            probe.ReleaseFirst.TrySetResult();
            await Task.WhenAll(pending, next).WaitAsync(Timeout);
        } finally {
            probe.ReleaseFirst.TrySetResult();
        }
    }

    [Fact]
    public async Task ReceiverLimitsSessionsAndRecoversAfterAsyncFailure() {
        using var f = new RoutingFixture();
        var probe = new DispatchProbe();
        using var receiver = CreateReceiver(f, probe);
        receiver.Enqueue(TestMessages.Group("first"));
        receiver.Enqueue(TestMessages.Group("fail"));
        receiver.Enqueue(TestMessages.Group("last"));
        receiver.Enqueue(TestMessages.Group("second", "QQ"));
        receiver.Enqueue(TestMessages.Direct("third"));
        var drains = Enumerable.Range(0, 8).Select(_ => Task.Run(receiver.ProcessPendingAsync)).ToArray();
        await Task.WhenAll(probe.First.Task, probe.Second.Task).WaitAsync(Timeout);
        Assert.Equal(2, probe.Calls.Count);
        probe.ReleaseSecond.SetResult();
        await probe.Third.Task.WaitAsync(Timeout);
        Assert.Equal(3, probe.Calls.Count);
        probe.ReleaseFirst.SetResult();
        await Task.WhenAll(drains).WaitAsync(Timeout);
        Assert.Equal(["third", "fail", "last"], probe.Calls.Skip(2));
        Assert.Contains(f.Messages, text => text.Contains("dispatch probe failure"));
    }

    [Fact]
    public async Task RestartPreservesPendingOrderAndShutdownWaitsForUncooperativeHandler() {
        using var f = new RoutingFixture();
        var probe = new DispatchProbe();
        using var receiver = CreateReceiver(f, probe);
        receiver.Enqueue(TestMessages.Group("first"));
        receiver.Enqueue(TestMessages.Group("second"));
        var pending = receiver.ProcessPendingAsync();
        await probe.First.Task.WaitAsync(Timeout);
        receiver.Stop();
        Assert.True(probe.FirstToken.IsCancellationRequested);
        receiver.Start();
        var restarted = receiver.ProcessPendingAsync();
        Assert.Single(probe.Calls);
        probe.ReleaseFirst.SetResult();
        await probe.Second.Task.WaitAsync(Timeout);
        var shutdown = receiver.ShutdownAsync();
        Assert.False(shutdown.IsCompleted);
        probe.ReleaseSecond.SetResult();
        await Task.WhenAll(pending, restarted, shutdown).WaitAsync(Timeout);
        Assert.Equal(["first", "second"], probe.Calls);
    }

    private sealed class SuspendedClient : IPlatformClient {
        public Platform Platform => Platform.QQ;
        public bool IsEnabled => true;
        public readonly TaskCompletionSource Enter = Signal();
        public int Sends;
        public ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public async ValueTask<SendResult> SendAsync(Reply reply, CancellationToken cancellationToken = default) {
            Sends++;
            Enter.TrySetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            return SendResult.Sent("unreachable");
        }
    }

    [Fact]
    public async Task SenderCancelsCurrentRequestWithoutDrainingOrAcceptingMore() {
        var client = new SuspendedClient();
        using var sender = new MessageSender(EnvironmentForTest(), [client], Logger);
        var reply = TestMessages.ToGroup("test");
        await sender.SendMessageAsync([reply, reply, reply]);
        var sending = sender.DrainOnceAsync(false).AsTask();
        await client.Enter.Task.WaitAsync(Timeout);
        await sender.ShutdownAsync().WaitAsync(Timeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendMessageAsync(reply).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendMessageAsync([reply]).AsTask());
        await sender.DrainOnceAsync(false);
        Assert.Equal(1, client.Sends);
        Assert.Contains(_logs, m => m.Contains("待发 2，发送中结果未知 1"));
    }
}
