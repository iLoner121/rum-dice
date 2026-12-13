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
            EventTable = [f.Bundle.EventTable[0] with { EventType = (AllType)999 }]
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
            InnerServiceTable = [f.Bundle.InnerServiceTable[0] with { Prefix = "DRAW:" }]
        }));

        Assert.Equal(["builtin"], f.Manager.LoadedSourceTable);
        Assert.False(f.Match.TryMatchMessage("new", out _));
        f.Events.HandleGroupMessage(new GroupMsg { Msg = "echo" });
        await f.Events.HandleEvent(AllType.Start, new Post());
        Assert.Equal(["pong", "pong", "greeting"], f.Sender.Sent.Select(s => s.Text));
        Assert.Equal("value(draw:x)", f.Client.UseMyService("{draw:x}"));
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
                e.EventType == AllType.Start)]
        };
        Assert.False(f.Manager.Unload("first"));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(first));
        f.Manager.Load(first);
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(first));
        f.Manager.Load(second);
        await f.Events.HandleEvent(AllType.Start, new Post());
        f.Manager.Reload(first with { EventTable = [] });
        Assert.True(f.Match.TryMatchMessage("win", out var match));
        Assert.Equal("first", match.Rule.SourceId);
        await f.Events.HandleEvent(AllType.Start, new Post());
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
        await f.Events.HandleEvent(AllType.Start, new Post());
        Assert.Equal(3, f.Sender.Sent.Count);
    }

    [Fact]
    public void InFlightLookupFinishesOnOriginalIndexAndNextLookupUsesReloadedRules() {
        using var f = new RoutingFixture();
        var rules = new List<MessageRule> { f.Rule("go", priority: 1), f.Rule("go", priority: 2) };
        f.Manager.Load(f.Source("routes") with { MessageRuleTable = rules });
        rules.Clear();
        f.Manager.Load(f.Source("other"));

        Assert.True(f.Match.TryMatchMessage("go", out var original, rule => {
            if (rule.Priority != 1)
                return true;
            f.Manager.Reload(f.Source("routes", f.Rule("new", priority: int.MaxValue)));
            return false;
        }));
        Assert.Equal(2, original.Rule.Priority);
        Assert.False(f.Match.TryMatchMessage("go", out _));
        Assert.True(f.Match.TryMatchMessage("new", out var next));
        Assert.Equal(int.MaxValue, next.Rule.Priority);
    }

    [Fact]
    public async Task ReadersSeeOnlyCompleteRulesDuringConcurrentReloads() {
        using var f = new RoutingFixture();
        var inner = f.Bundle.InnerServiceTable[0];
        var first = f.Source("live", f.Rule("go", priority: 1)) with {
            InnerServiceTable = [inner with { Prefix = "draw:" }]
        };
        var second = f.Source("live", f.Rule("g", MessageMatchType.Prefix, priority: 2)) with {
            InnerServiceTable = [inner with { Prefix = "draw:card" }]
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
                Assert.True(f.Match.TryMatchInnerService("draw:card", out var service));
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
        f.Timer.SetTimer(_ => callbacks++, 1, 4);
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
        f.Timer.SetTimer(_ => callbacks++, "18:30:15", 2);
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
        Assert.Throws<ArgumentException>(() => f.Timer.SetTimer(_ => { }, "bad time"));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Timer.SetTimer(_ => { }, 0));
    }
}
