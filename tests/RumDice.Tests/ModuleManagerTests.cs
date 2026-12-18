using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class ModuleManagerTests {
    private sealed class CountingActivator : IModuleActivator {
        public int Resolutions { get; private set; }

        public object Resolve(IServiceProvider scopedProvider, Type serviceType) {
            Resolutions++;
            return scopedProvider.GetRequiredService(serviceType);
        }
    }

    [Fact]
    public async Task InvalidReloadLeavesAllThreeComponentsAndActivatorIntact() {
        using var f = new RoutingFixture();
        var activator = new CountingActivator();
        var interval = f.Bundle.TimerTable.Single(r => !r.IsClock);
        f.Manager.Load(f.Bundle with { TimerTable = [interval] }, activator);

        var next = f.Source("builtin", f.Rule("new"));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Manager.Reload(next with {
            TimerTable = [interval with { IntervalSeconds = 0 }]
        }));
        Assert.Throws<ArgumentException>(() => f.Manager.Reload(next with {
            TimerTable = [interval with { IsClock = true, ClockTime = "25:66:00" }]
        }));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(next with {
            EventTable = [f.Bundle.EventTable[0] with { EventType = (EventType)999 }]
        }));
        Assert.Throws<RegexParseException>(() => f.Manager.Reload(f.Source("builtin", f.Rule("new"),
            f.Rule("(", MessageMatchType.Regex))));
        Assert.Throws<ArgumentException>(() => f.Manager.Reload(f.Source("builtin",
            f.Rule("a", MessageMatchType.Regex) with { TimeoutMs = -1 })));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("broken", f.Rule("   "))));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("builtin", f.Rule("x", scope: 0))));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("builtin",
            f.Rule("x") with { Method = null! })));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(next with {
            EventTable = [f.Bundle.EventTable[0] with { Method = null! }]
        }));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(next with {
            TimerTable = [interval with { DeclaringType = null! }]
        }));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("dup") with {
            InlineTable = [f.Bundle.InlineTable[0] with { Prefix = "DRAW:" }]
        }));

        Assert.Equal(["builtin"], f.Manager.LoadedSourceTable);
        Assert.False(f.Match.TryMatchMessage("new", out _));
        await f.Dispatch(TestMessages.Group("echo"));
        await f.Events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        Assert.Equal(["pong", "pong", "greeting"], f.Sender.Sent.Select(s => s.Text));
        Assert.Equal("value(draw:x)", f.Processor.Expand("{draw:x}"));
        f.Timer.RunDue(DateTimeOffset.Now.AddMinutes(3));
        Assert.Equal(["tick"], f.Log.Calls);
        Assert.Equal(5, activator.Resolutions);
        Assert.Equal(5, f.Log.Disposed);
        Assert.Empty(f.Diagnostics);
    }

    [Fact]
    public async Task LoadReloadUnloadRetainOrderAndReplaceOnlyOneSource() {
        using var f = new RoutingFixture();
        var first = f.Source("first", f.Rule("win", MessageMatchType.Contains)) with {
            EventTable = [f.Bundle.EventTable.First(e => e.Method.Name == nameof(EchoModule.Echo))]
        };
        var second = f.Source("second", f.Rule("win", MessageMatchType.Contains)) with {
            EventTable = [f.Bundle.EventTable.First(e => e.Method.Name == nameof(EchoModule.Greet) &&
                e.EventType == EventType.MessageReceived)]
        };
        Assert.False(f.Manager.Unload("first"));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(first));
        f.Manager.Load(first);
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(first));
        f.Manager.Load(second);
        await f.Events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        f.Manager.Reload(first with { EventTable = [] });
        Assert.True(f.Match.TryMatchMessage("win", out var match));
        Assert.Equal("first", match.Rule.SourceId);
        await f.Events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        Assert.Equal(["pong", "greeting", "greeting"], f.Sender.Sent.Select(item => item.Text));
        Assert.True(f.Manager.Unload("first"));
        Assert.True(f.Match.TryMatchMessage("win", out match));
        Assert.Equal("second", match.Rule.SourceId);
        f.Manager.Load(first);
        f.Manager.Reload(second);
        Assert.Equal(["second", "first"], f.Manager.LoadedSourceTable);
        Assert.True(f.Match.TryMatchMessage("win", out match));
        Assert.Equal("second", match.Rule.SourceId);
        Assert.True(f.Manager.Unload("first"));
        Assert.True(f.Manager.Unload("second"));
        Assert.False(f.Match.TryMatchMessage("win", out _));
        await f.Events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        Assert.Equal(3, f.Sender.Sent.Count);
    }

    [Fact]
    public void RegistrationBindsAllKindsWithoutChangingScannedDeclarationsOrRuleEquality() {
        using var f = new RoutingFixture();
        var raw = f.Bundle;
        var prepared = ModuleSource.Prepare(raw, DIModuleActivator.Default).Bundle;

        Assert.All(raw.MessageRuleTable, rule => Assert.False(rule.Handler.IsBound));
        Assert.All(raw.InlineTable, rule => Assert.False(rule.Handler.IsBound));
        Assert.All(raw.EventTable, rule => Assert.False(rule.Handler.IsBound));
        Assert.All(raw.TimerTable, rule => Assert.False(rule.Handler.IsBound));
        Assert.All(prepared.MessageRuleTable, rule => Assert.True(rule.Handler.IsBound));
        Assert.All(prepared.InlineTable, rule => Assert.True(rule.Handler.IsBound));
        Assert.All(prepared.EventTable, rule => Assert.True(rule.Handler.IsBound));
        Assert.All(prepared.TimerTable, rule => Assert.True(rule.Handler.IsBound));

        Assert.Equal(raw.MessageRuleTable, prepared.MessageRuleTable);
        Assert.Equal(raw.InlineTable, prepared.InlineTable);
        Assert.Equal(raw.EventTable, prepared.EventTable);
        Assert.Equal(raw.TimerTable, prepared.TimerTable);
        Assert.Equal(raw.MessageRuleTable[0].GetHashCode(), prepared.MessageRuleTable[0].GetHashCode());
        var timer = prepared.TimerTable[0];
        Assert.Same(timer.Handler, f.Timer.PrepareSchedules([timer]).Single().Handler);
    }

    [Fact]
    public void RuleCopiesKeepBindingsOnlyWhileTheMethodDeclarationIsUnchanged() {
        using var f = new RoutingFixture();
        var bound = ModuleSource.Prepare(f.Bundle, DIModuleActivator.Default).Bundle;
        var inline = bound.InlineTable.Single(rule => rule.Prefix == "roll");
        var alias = inline with { Prefix = "alias" };
        Assert.Same(inline.Handler, alias.Handler);

        var draw = typeof(EchoModule).GetMethod(nameof(EchoModule.Draw))!;
        var edited = inline with { Method = draw };
        Assert.False(edited.Handler.IsBound);
        Assert.Same(draw, edited.Method);
        Assert.True(inline.Handler.IsBound);
        Assert.Equal(nameof(EchoModule.Roll), inline.Method.Name);

        var listener = bound.EventTable[0] with { DeclaringType = typeof(object) };
        var timer = bound.TimerTable[0] with { Activator = new CountingActivator() };
        Assert.False(listener.Handler.IsBound);
        Assert.False(timer.Handler.IsBound);
        Assert.True(bound.EventTable[0].Handler.IsBound);
        Assert.True(bound.TimerTable[0].Handler.IsBound);
    }

    [Fact]
    public void RuleConstructorsAndDeconstructionPreserveThePublicContract() {
        using var f = new RoutingFixture();
        var bundle = f.Bundle;
        var inline = bundle.InlineTable[0];
        var (prefix, source, module, method, activator) = inline;
        Assert.Equal(inline, new InlineRule(Prefix: prefix, SourceId: source, DeclaringType: module,
            Method: method, Activator: activator));

        var message = new MessageRule(source, module, method, activator, 3, ChatScope.Both,
            MessageMatchType.Exact, ["echo"]);
        var (id, type, callback, factory, priority, scope, match, patterns, sensitive, whole, timeout) = message;
        Assert.Equal(message, new MessageRule(id, type, callback, factory, priority, scope, match, patterns));
        Assert.False(sensitive);
        Assert.False(whole);
        Assert.Equal(200, timeout);

        var (eventType, eventSource, eventModule, listener, eventActivator) = bundle.EventTable[0];
        Assert.Equal(bundle.EventTable[0], new EventBinding(eventType, eventSource, eventModule, listener, eventActivator));
        var (timerSource, timerModule, tick, clock, seconds, time, count, timerActivator) = bundle.TimerTable[0];
        Assert.Equal(bundle.TimerTable[0], new TimerRule(timerSource, timerModule, tick, clock, seconds, time,
            count, timerActivator));
    }

    [Fact]
    public async Task HandwrittenSourcesSortHandlersOnceAndKeepSameMethodDeclarationOrder() {
        using var f = new RoutingFixture();
        var echo = f.Rule("go", MessageMatchType.Contains);
        var roll = echo with { Method = typeof(EchoModule).GetMethod(nameof(EchoModule.Roll))! };
        var longer = echo with { PatternTable = ["go now"] };
        var listeners = f.Bundle.EventTable
            .Where(binding => binding.EventType == EventType.MessageReceived)
            .OrderByDescending(binding => binding.Method.Name, StringComparer.Ordinal)
            .ToArray();
        f.Manager.Load(f.Source("ordered", roll, longer, echo) with { EventTable = listeners });
        Assert.True(f.Match.TryMatchMessage("GO NOW", out var match));
        Assert.Equal(nameof(EchoModule.Echo), match.Rule.Method.Name);
        Assert.Equal("GO NOW", match.MatchedText);
        await f.Events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        Assert.Equal(["pong", "greeting"], f.Sender.Sent.Select(s => s.Text));
    }

    [Fact]
    public async Task AliasesShareTheirHandlerAndOnlyReloadingTheirSourceRebindsIt() {
        using var f = new RoutingFixture();
        var first = new CountingActivator();
        var second = new CountingActivator();
        f.Manager.Load(f.Bundle, first);
        Assert.True(f.Match.TryMatchMessage(".Roll1d20", out var command));
        Assert.True(f.Match.TryMatchMessage("roll", out var bare));
        Assert.Same(command.Rule.Handler, bare.Rule.Handler);
        Assert.Same(first, bare.Rule.Handler.Activator);
        Assert.True(f.Match.TryMatchInline("draw:x", out var inner));

        f.Manager.Load(f.Source("other"));
        Assert.True(f.Match.TryMatchMessage(".r", out var same));
        Assert.Same(command.Rule.Handler, same.Rule.Handler);
        Assert.True(f.Match.TryMatchInline("draw:x", out var sameInner));
        Assert.Same(inner.Handler, sameInner.Handler);

        var edited = command.Rule with { Method = typeof(EchoModule).GetMethod(nameof(EchoModule.Echo))! };
        Assert.False(edited.Handler.IsBound);
        f.Manager.Reload(f.Source("builtin", edited), second);
        Assert.True(f.Match.TryMatchMessage(".r", out var changed));
        Assert.Same(second, changed.Rule.Activator);
        Assert.Same(first, command.Rule.Activator);
        await f.Dispatch(TestMessages.Group(".r"));
        Assert.Equal("pong", Assert.Single(f.Sender.Sent).Text);
        Assert.Equal(0, first.Resolutions);
        Assert.Equal(1, second.Resolutions);
    }

    [Fact]
    public async Task StandaloneTimerPreparationBindsRawRulesAndRetainsTheirIdentity() {
        using var f = new RoutingFixture();
        var raw = f.Bundle.TimerTable.Single(r => !r.IsClock);
        var items = f.Timer.PrepareSchedules([raw]);
        f.Timer.CommitSchedules(items);
        Assert.False(raw.Handler.IsBound);
        var now = DateTimeOffset.Now.AddMinutes(2);
        await f.Timer.RunDueAsync(now);
        Assert.Same(items[0], f.Timer.PrepareSchedules([raw]).Single());
        Assert.Equal(1, items[0].RemainingCount);
        Assert.Throws<InvalidOperationException>(() => f.Timer.PrepareSchedules([raw with {
            Method = typeof(EchoModule).GetMethod(nameof(EchoModule.Draw))!
        }]));
        await f.Timer.RunDueAsync(now.AddMinutes(1));
        Assert.Equal(["tick", "tick"], f.Log.Calls);
    }

    [Fact]
    public async Task InFlightLookupFinishesOnOriginalIndexAndNextLookupUsesReloadedRules() {
        using var f = new RoutingFixture();
        var rules = new List<MessageRule> { f.Rule("go", priority: 1), f.Rule("go", priority: 2) };
        f.Manager.Load(f.Source("routes") with { MessageRuleTable = rules });
        rules.Clear();
        f.Manager.Load(f.Source("other"));

        Assert.True(f.Match.TryMatchMessage("go", out var original, rule => {
            if (rule.Priority != 1)
                return true;
            var replacement = f.Rule("new", priority: int.MaxValue) with {
                Method = typeof(EchoModule).GetMethod(nameof(EchoModule.Roll))!
            };
            f.Manager.Reload(f.Source("routes", replacement));
            return false;
        }));
        Assert.Equal(2, original.Rule.Priority);
        using var module = new EchoModule(f.Log);
        var reply = await original.Rule.Handler.Invoker(module, TestMessages.Group(), default);
        Assert.Equal("pong", Assert.IsType<Send>(Assert.Single(reply)).Text);
        Assert.False(f.Match.TryMatchMessage("go", out _));
        Assert.True(f.Match.TryMatchMessage("new", out var next));
        Assert.Equal(int.MaxValue, next.Rule.Priority);
        var nextReply = await next.Rule.Handler.Invoker(module, TestMessages.Group(), default);
        Assert.Equal("rolled", Assert.IsType<Send>(Assert.Single(nextReply)).Text);
    }

    [Fact]
    public async Task ReadersSeeOnlyCompleteRulesDuringConcurrentReloads() {
        using var f = new RoutingFixture();
        var inner = f.Bundle.InlineTable[0];
        var first = f.Source("live", f.Rule("go", priority: 1)) with {
            InlineTable = [inner with { Prefix = "draw:" }]
        };
        var second = f.Source("live", f.Rule("g", MessageMatchType.Prefix, priority: 2)) with {
            InlineTable = [inner with { Prefix = "draw:card" }]
        };
        f.Manager.Load(first);

        const int readerCount = 4;
        using var barrier = new Barrier(readerCount + 1);
        Task RunWorker(Action<int> step) => Task.Factory.StartNew(() => {
            try {
                for (int round = 0; round < 200; round++) {
                    barrier.SignalAndWait();
                    step(round);
                }
            } finally {
                barrier.RemoveParticipant();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        void Read(int _) {
            for (int i = 0; i < 64; i++) {
                Assert.True(f.Match.TryMatchMessage("GO", out var match));
                Assert.True((match.Rule.Priority, match.Rule.Type, match.MatchedText) is
                    (1, MessageMatchType.Exact, "GO") or (2, MessageMatchType.Prefix, "G"));
                // 两次调用之间可以发布新快照，各自必须命中完整的规则。
                Assert.True(f.Match.TryMatchInline("draw:card", out var service));
                Assert.True(service.Prefix is "draw:" or "draw:card");
                Assert.Equal("live", service.SourceId);
            }
        }

        var readers = Enumerable.Range(0, readerCount).Select(_ => RunWorker(Read)).ToArray();
        var writer = RunWorker(round => f.Manager.Reload(round % 2 == 0 ? second : first));
        await Task.WhenAll(readers.Append(writer));
        Assert.Empty(f.Diagnostics);
    }

    [Fact]
    public void TimerPreservesUnchangedSourcesCountsAndIndependentDelegates() {
        using var f = new RoutingFixture();
        var interval = f.Bundle.TimerTable.Single(t => !t.IsClock);
        var scheduled = f.Source("schedule") with { TimerTable = [interval] };
        int callbacks = 0;
        f.Timer.SetTimer(() => callbacks++, 1, 4);
        f.Manager.Load(scheduled);
        var now = DateTimeOffset.Now.AddMinutes(2);
        f.Timer.RunDue(now);
        f.Manager.Load(f.Source("other"));
        f.Timer.RunDue(now.AddMinutes(1));
        f.Manager.Unload("other");
        f.Timer.RunDue(now.AddMinutes(2));
        Assert.Equal(["tick", "tick"], f.Log.Calls);
        Assert.Equal(2, f.Log.Disposed);
        f.Manager.Unload("schedule");
        f.Timer.RunDue(now.AddMinutes(3));
        f.Timer.RunDue(now.AddMinutes(4));
        Assert.Equal(4, callbacks);
        Assert.Equal(2, f.Log.Disposed);
        Assert.Empty(f.Diagnostics);
    }

    [Fact]
    public void ClockAndModuleSchedulesUseValidatedTimesAndIndependentRepeatCounts() {
        using var f = new RoutingFixture();
        var clock = f.Bundle.TimerTable.Single(t => t.IsClock);
        var interval = f.Bundle.TimerTable.Single(t => !t.IsClock);
        var prepared = f.Timer.PrepareSchedules([clock, interval]);
        Assert.Equal(0, prepared[0].LastRunTimestamp);
        Assert.True(prepared[1].LastRunTimestamp > 0);
        f.Manager.Load(f.Source("clock") with { TimerTable = [clock] });
        int callbacks = 0;
        f.Timer.SetTimer(() => callbacks++, "18:30:15", 2);
        var now = new DateTimeOffset(2030, 10, 15, 18, 30, 15, TimeSpan.Zero);
        f.Timer.RunDue(now.AddSeconds(-1));
        Assert.Empty(f.Log.Calls);
        f.Timer.RunDue(now);
        f.Timer.RunDue(now);
        Assert.Equal(1, callbacks);
        f.Timer.RunDue(now.AddDays(1));
        Assert.Equal(2, callbacks);
        Assert.Equal(["tick"], f.Log.Calls);
        Assert.Equal(1, f.Log.Disposed);
        Assert.Throws<ArgumentException>(() => f.Timer.SetTimer(() => { }, "bad time"));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Timer.SetTimer(() => { }, 0));
    }
}
