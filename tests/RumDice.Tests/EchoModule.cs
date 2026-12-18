using Microsoft.Extensions.DependencyInjection;
using RumDice.Framework;

namespace RumDice.Tests;

[RumModule(ServiceLifetime.Scoped)]
[Priority(7)]
[ChatScope(ChatScope.Group)]
public sealed class EchoModule(CallLog log) : IDisposable {
    [ExactMatch("echo", "say hello")]
    [KeyWordMatch("say something", WholeWord = true)]
    [EventListener(EventType.MessageReceived)]
    public string Echo(Post _) => "pong";

    [CommandMatch("r", "roll", AllowBare = true)]
    [ChatScope(ChatScope.Both)]
    [Priority(int.MinValue)]
    [Inline("roll")]
    public string Roll() => "rolled";

    [CommandMatch("check", RequireSeparator = true, AllowBare = true)]
    public string Check(Post _) => "checked";

    [EventListener(EventType.MessageReceived)]
    public string Greet(Post _) => "greeting";

    [Inline("draw:")]
    [Inline("draw:special:")]
    public string Draw(string expression) => $"value({expression})";

    [EventListener(EventType.Start)]
    [Schedule(60, 2)]
    [Schedule("18:30:15", 1)]
    public void Tick() => log.Calls.Add("tick");

    public void Dispose() => log.Disposed++;
}
