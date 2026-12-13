using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Framework;

namespace RumDice.Tests;

public sealed class CallLog {
    public List<string> Calls { get; } = [];
    public int Disposed { get; set; }
}

[RumModule(ServiceLifetime.Scoped)]
[Priority(7)]
[ChatScope(ChatScope.Group)]
public sealed class EchoModule(CallLog log) : IDisposable {
    [ExactMatch("echo", "say hello")]
    [KeyWordMatch("say something", WholeWord = true)]
    [EventListener(AllType.Start)]
    public string Echo(Post _) => "pong";

    [CommandMatch("r", "roll", AllowBare = true)]
    [ChatScope(ChatScope.Both)]
    [Priority(int.MinValue)]
    public string Roll(Post _) => "rolled";

    [CommandMatch("check", RequireSeparator = true, AllowBare = true)]
    public string Check(Post _) => "checked";

    [EventListener(AllType.Start)]
    [EventListener(AllType.Post)]
    public string Greet(Post _) => "greeting";

    [InnerService("draw:")]
    [InnerService("draw:special:")]
    public string Draw(string expression) => $"value({expression})";

    [Schedule(60, 2)]
    [Schedule("18:30:15", 1)]
    public void Tick(Post _) => log.Calls.Add("tick");

    public void Dispose() => log.Disposed++;
}

internal sealed class RoutingFixture : IDisposable {
    public CallLog Log { get; } = new();
    public RecordingSender Sender { get; } = new();
    public List<string> Diagnostics { get; } = [];
    public MatchCenter Match { get; }
    public ModuleManager Manager { get; }
    public EventManager Events { get; }
    public RumTimer Timer { get; }
    public MessageProcessor Processor { get; }
    public ModuleBundle Bundle { get; }
    private readonly ServiceProvider _provider;

    public RoutingFixture() {
        var logger = InterfaceStub.Create<IRumLogger>((method, _) => {
            if (method.Name is "Error" or "Warn")
                Diagnostics.Add(method.Name);
            return null;
        });
        _provider = new ServiceCollection()
            .AddSingleton(Log)
            .AddRumModules([typeof(EchoModule).Assembly])
            .BuildServiceProvider(validateScopes: true);
        var factory = _provider.GetRequiredService<IServiceScopeFactory>();
        Match = new MatchCenter(logger);
        Events = new EventManager(Match, factory, logger, Sender.Client);
        Timer = new RumTimer(factory, logger);
        Processor = new MessageProcessor(Match, factory, logger);
        Manager = new ModuleManager(Match, Events, Timer);
        Bundle = _provider.GetRequiredService<ModuleBundle>();
    }

    public MessageRule Rule(string pattern, MessageMatchType matchType = MessageMatchType.Exact,
        int priority = 3, bool sensitive = false, bool wholeWord = false, ChatScope scope = ChatScope.Both) =>
        Bundle.MessageRuleTable.First(r => r.Method.Name == nameof(EchoModule.Echo)) with {
            Priority = priority,
            PatternTable = [pattern],
            Type = matchType,
            CaseSensitive = sensitive,
            WholeWord = wholeWord,
            Scope = scope
        };

    public ModuleBundle Source(string id, params MessageRule[] rules) => new(id, rules, [], [], []);

    public void Dispose() {
        Timer.Dispose();
        _provider.Dispose();
    }
}
