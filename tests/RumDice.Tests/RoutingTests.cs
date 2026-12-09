using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class RoutingTests {
    public sealed class EchoService { public string Echo(Post _) => "pong"; }

    private readonly IRumLogger logger = InterfaceStub.Create<IRumLogger>((_, _) => null);
    private readonly MatchCenter matchCenter;
    private readonly RecordingSender sender = new();
    private readonly EchoService service = new();
    private static readonly MethodInfo Echo = typeof(EchoService).GetMethod(nameof(EchoService.Echo))!;

    public RoutingTests() => matchCenter = new MatchCenter(logger);

    private EventManager Create() {
        var services = InterfaceStub.Create<IServiceManager>((m, args) =>
            m.Name == "GetService" && (Type)args![0]! == typeof(EchoService) ? service
                : throw new InvalidOperationException(m.Name));
        return new EventManager(matchCenter, services, new ServiceCollection().BuildServiceProvider(), logger, sender.Client);
    }

    private void Add(string name, string keyword, int priority = 3, int scope = 2, MethodInfo? target = null) {
        matchCenter.RegisterCommand(
            new List<KeyWordAttribute> { new KeyWordAttribute(keyword, isFullMatch: true) },
            name,
            new MyMethodInfo(target ?? Echo) { Priority = priority, Scope = scope });
    }

    [Fact]
    public void ExactCommandResolvesRealMethod() {
        Add("echo", "echo");
        Assert.True(Create().MatchFunc("echo", 1, out var method));
        Assert.Equal(Echo, method);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("echo extra")]
    public void NonmatchingInputDoesNotResolve(string input) {
        Add("echo", "echo");
        Assert.False(Create().MatchFunc(input, 1, out var method));
        Assert.Null(method);
    }

    [Fact]
    public void GroupOnlyCommandIsExcludedFromPrivateRouting() {
        Add("echo", "echo", scope: 1);
        Assert.False(Create().MatchFunc("echo", 1, out _));
        Assert.True(Create().MatchFunc("echo", 3, out _));
    }

    [Fact]
    public void SmallerPriorityWinsEvenWhenRegisteredLater() {
        var high = typeof(string).GetMethod(nameof(string.ToString), Type.EmptyTypes)!;
        Add("low", "echo", priority: 5);
        Add("high", "echo", priority: 1, target: high);
        Assert.True(Create().MatchFunc("echo", 1, out var method));
        Assert.Equal(high, method);
    }

    [Fact]
    public async Task EventInvokesHandlerAndRecordsReplyWithoutNetwork() {
        var kind = Enum.GetValues<AllType>()[0];
        matchCenter.RegisterListener(kind, new MyMethodInfo(Echo));
        var post = new GroupMsg { Msg = "echo" };
        await Create().HandleEvent(kind, post);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("pong", sent.Text);
        Assert.Same(post, sent.Context);
    }

    [Fact]
    public async Task EventWithoutListenersSendsNothing() {
        await Create().HandleEvent(Enum.GetValues<AllType>()[0], new GroupMsg());
        Assert.Empty(sender.Sent);
    }
}
