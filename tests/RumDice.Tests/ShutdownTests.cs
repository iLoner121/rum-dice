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

        protected override Task SendCoreAsync(Reply reply, string account, CancellationToken token) => Task.CompletedTask;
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
    public async Task ReceiverDropsPendingAndLateEventsWithoutCancellingActiveHandler() {
        using var f = new RoutingFixture();
        using var receiver = new PostReceiver(EnvironmentForTest(), f.Events, f.Match, f.Executor, Logger);
        var handler = new Handler();
        var type = typeof(Handler);
        f.Manager.Load(f.Source("probe", new MessageRule("probe", type, type.GetMethod("Handle")!, handler,
            1, ChatScope.Both, MessageMatchType.Exact, ["hold"])), handler);
        receiver.Enqueue(TestMessages.Group("hold"));
        receiver.ProcessPending();
        await handler.Enter.Task.WaitAsync(Timeout);
        receiver.Enqueue(TestMessages.Group("hold"));
        receiver.Dispose();
        Assert.False(handler.Received.CanBeCanceled);
        Assert.False(handler.Finished.Task.IsCompleted);
        receiver.Enqueue(TestMessages.Group("hold"));
        receiver.ProcessPending();
        Assert.Equal(1, handler.Calls);
        Assert.Contains(_logs, m => m.Contains("未处理 1"));
        handler.Release.TrySetResult();
        await handler.Finished.Task.WaitAsync(Timeout);
        Assert.Empty(f.Messages);
    }

    private sealed class SuspendedClient : IPlatformClient {
        public Platform Platform => Platform.QQ;
        public bool IsEnabled => true;
        public readonly TaskCompletionSource Enter = Signal();
        public int Sends;
        public ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public async ValueTask SendAsync(Reply reply, CancellationToken cancellationToken = default) {
            Sends++;
            Enter.TrySetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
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
