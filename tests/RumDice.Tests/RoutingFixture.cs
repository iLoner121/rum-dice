using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Framework;

namespace RumDice.Tests;

internal sealed class RoutingFixture : IDisposable {
    public CallLog Log { get; } = new();
    public RecordingSender Sender { get; } = new();
    public List<string> Diagnostics { get; } = [];
    public ReplyRenderer Renderer { get; }
    public MatchCenter Match { get; }
    public ModuleManager Manager { get; }
    public ModuleExecutor Executor { get; }
    public ValueTask Dispatch(Message message) => Match.HandleMessageAsync(message, Executor);
    public EventManager Events { get; }
    public RumTimer Timer { get; }
    public MessageProcessor Processor { get; }
    public ModuleBundle Bundle { get; }
    private readonly ServiceProvider _provider;

    public List<string> Messages { get; } = [];
    public IRumLogger Logger { get; }
    public RoutingFixture(RenderLimits? limits = null, params IReplyOverrideProvider[] providers) {
        var logger = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (method.Name is "Error" or "Warn") {
                Diagnostics.Add(method.Name);
                Messages.Add($"{args![0]} {args[1]}");
            }
            return null;
        });
        Logger = logger;
        _provider = new ServiceCollection()
            .AddSingleton(Log)
            .AddRumModules([typeof(EchoModule).Assembly])
            .BuildServiceProvider(validateScopes: true);
        limits ??= new();
        var naming = new ReplyNaming("RumDice.Module");
        var env = RuntimeEnv.Create(AppContext.BaseDirectory, new AppSetting());
        var texts = new ReplyTextStore(new DataCenter(logger, env), env, logger, limits);
        var factory = _provider.GetRequiredService<IServiceScopeFactory>();
        Renderer = new ReplyRenderer(providers, factory, limits, logger, texts);
        Match = new MatchCenter(logger);
        Executor = new ModuleExecutor(factory, logger, new ActionExecutor(Sender.Client), Renderer, limits);
        Events = new EventManager(Executor, logger);
        Timer = new RumTimer(Executor, logger, naming, limits);
        Processor = new MessageProcessor(Renderer);
        Manager = new ModuleManager(Match, Events, Timer, Renderer, naming, limits);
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
