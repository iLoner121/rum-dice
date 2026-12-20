using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Framework;

namespace RumDice.Tests;

internal sealed class RoutingFixture : IDisposable {
    public CallLog Log { get; } = new();
    public RecordingSender Sender { get; } = new();
    public List<string> Diagnostics { get; } = [];
    public MatchCenter Match { get; }
    public ModuleManager Manager { get; }
    public ModuleExecutor Executor { get; }
    public ValueTask Dispatch(Message message) => Match.HandleMessageAsync(message, Executor);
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
        Executor = new ModuleExecutor(factory, logger, new ActionExecutor(Sender.Client));
        Events = new EventManager(Executor, logger);
        Timer = new RumTimer(Executor, logger);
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
