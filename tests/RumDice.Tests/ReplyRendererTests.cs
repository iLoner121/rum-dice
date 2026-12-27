using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class ReplyRendererTests {
    private sealed record OtherAction : BotAction;

    private sealed class Probe : IModuleActivator {
        public OtherAction Other { get; } = new();

        [ReplyText("收到 {name}{split}已完成", "name")]
        public BotAction[] Mixed() => [
            new Reply(ReplyData.From(("name", "小明"))) { QuoteId = "quote" },
            Other,
            new Reply("{name}")
        ];

        public List<Context> Calls { get; } = [];
        public List<Reply> Batch { get; set; } = [];
        public Func<string, ReplyData?> Respond { get; set; } = s => ReplyData.From(s);
        public Action? Reload { get; set; }
        public object Resolve(IServiceProvider scopedProvider, Type serviceType) => this;

        public void Listen(Post post, Context context) {
            Calls.Add(context);
            Reload?.Invoke();
        }

        [ReplyText("{player} 从【{deck}】获得了 {result}！", "result")]
        public async ValueTask<ReplyData> Reward(Context context, Message message) {
            await Task.Yield();
            Calls.Add(context);
            return ReplyData.Template("{draw:随机奖励}");
        }

        public List<Reply> Send(Context context) {
            Calls.Add(context);
            return Batch;
        }

        [ReplyText("{result}", "result", OnInlineFailure = InlineFailure.Abort)]
        public List<Reply> Strict(Context context) => Send(context);

        public ReplyData? Service(Context context, string expression) {
            Calls.Add(context);
            return Respond(expression);
        }

        public string Player(Message message, string expression, Context context) {
            Calls.Add(context);
            return message.Sender.Name;
        }

        public async Task<string> Wait(Context context, CancellationToken token) {
            Calls.Add(context);
            await Task.Delay(Timeout.Infinite, token);
            return "";
        }

        public ReplyData Multi(Context context) {
            Calls.Add(context);
            return ReplyData.From(("result", "value"), ("name", "extra"));
        }

        public async Task<ReplyData> Pause(Context context) {
            Calls.Add(context);
            Entered.TrySetResult();
            await Release.Task;
            return ReplyData.Template("{deck}");
        }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ReplyData Invalid(Context a, Context b) => ReplyData.From("");
        [ReplyText("{1}", "result")]
        public ReplyData BadPlan() => ReplyData.From("");
        public ReplyData Duplicate() => ReplyData.From("");
        public ReplyData Duplicate(Context context) => ReplyData.From("");

        public static ModuleBundle Rules(string method = "Send", bool listen = false, bool timer = false) {
            var type = typeof(Probe);
            var activator = DIModuleActivator.Default;
            InlineRule Inline(string name, string handler = "Service") =>
                new(name, "test", type, type.GetMethod(handler)!, activator);
            return new("test",
                timer ? [] : [new("test", type, type.GetMethod(method)!, activator, 1, ChatScope.Both,
                    MessageMatchType.Prefix, ["go", "run"])],
                [Inline("player", "Player"), Inline("deck"), Inline("draw:"), Inline("check"), Inline("tail"),
                    Inline("quality"), Inline("bundle"), Inline("wait", "Wait"), Inline("multi", "Multi")],
                listen ? [new(EventType.MessageReceived, "test", type, type.GetMethod("Listen")!, activator)] : [],
                timer ? [new("test", type, type.GetMethod(method)!, false, 1, null, 1, activator)] : []);
        }
    }

    private static Reply Template(string text) => new(ReplyData.Template(text));
    private static Message Request => TestMessages.Group("  Go test");

    [Fact]
    public async Task BoundMethodReturnsFinishedRepliesAndPreservesOtherActionsWithoutExecutingThem() {
        using var f = new RoutingFixture();
        var probe = new Probe();
        var source = ModuleSource.Prepare(Probe.Rules("Mixed"), probe, f.Renderer);
        var handler = source.Bundle.MessageRuleTable.Single().Handler;
        var message = Request;
        var context = new CallHistory(DispatchType.Message, 1).Enter(CallType.MessageMatch, handler.HandlerId);

        var result = await handler.Invoker(probe, message, context, default);

        Assert.Collection(result,
            first => Check(first, "收到 小明", "quote"),
            second => Check(second, "已完成", null),
            other => Assert.Same(probe.Other, other),
            literal => Check(literal, "{name}", null));
        Assert.Empty(f.Sender.Sent);

        void Check(BotAction action, string text, string? quote) {
            var reply = Assert.IsType<Reply>(action);
            Assert.Null(reply.Data);
            Assert.Equal(text, reply.Text);
            Assert.Equal(message.Target, reply.Target);
            Assert.Same(message.Link, reply.Link);
            Assert.Equal(quote, reply.QuoteId);
        }
    }

    [Fact]
    public async Task RewardResolvesOnDemandAndTracksActualParentAcrossNestedTemplates() {
        using var f = new RoutingFixture();
        var probe = new Probe {
            Respond = name => name switch {
                "deck" => ReplyData.From("每日奖励"),
                "draw:随机奖励" => ReplyData.Template("宝箱里有{draw:稀有奖励}"),
                _ => ReplyData.From("屠龙宝刀")
            }
        };
        var rules = Probe.Rules("Reward");
        var command = rules.MessageRuleTable.Single() with { CommandForm = CommandForm.Bare, WholeWord = true };
        f.Manager.Load(rules with { MessageRuleTable = [command] }, probe);
        await f.Dispatch(Request);
        Assert.Equal("name 从【每日奖励】获得了 宝箱里有屠龙宝刀！", Assert.Single(f.Sender.Sent).Text);
        Assert.Equal([null, "player", "deck", "draw:随机奖励", "draw:稀有奖励"], probe.Calls.Select(c => c.InlineExpression));
        Assert.Equal("go", probe.Calls[0].Match?.Command?.Alias);
        Assert.All(probe.Calls.Skip(1), child => {
            Assert.Equal("Go", child.Match?.MatchedText);
            Assert.Null(child.Match?.Command);
        });
        Assert.Equal(4, probe.Calls.Last().Parent!.Id);
        Assert.Empty(f.Diagnostics);
    }

    [Fact]
    public async Task ListenerAndNestedBranchesShareOneHistory() {
        using var temp = new TemporaryDirectory();
        using var f = new RoutingFixture();
        using var receiver = new PostReceiver(RuntimeEnv.Create(temp.Root, new AppSetting()), f.Events, f.Match, f.Executor, f.Logger);
        var probe = new Probe {
            Batch = [Template("{player}{bundle}")],
            Respond = name => name switch {
                "bundle" => ReplyData.Template("{draw:武器}{draw:防具}"),
                "draw:武器" => ReplyData.Template("{quality}长剑"),
                "quality" => ReplyData.From("优质"),
                _ => ReplyData.From("铠甲")
            }
        };
        f.Manager.Load(Probe.Rules(listen: true), probe);
        await receiver.DispatchAsync(Request);
        Assert.Equal("name优质长剑铠甲", Assert.Single(f.Sender.Sent).Text);
        var context = probe.Calls.Last();
        Assert.Equal([null, null, 2L, 2L, 4L, 5L, 4L], context.Calls.Select(i => i.ParentId));
        Assert.Equal(EventType.MessageReceived, probe.Calls.First().EventType);
        Assert.Equal(DispatchType.Message, context.RootType);
        Assert.All(probe.Calls, c => Assert.Equal(context.TraceId, c.TraceId));
        Assert.All(context.Calls, i => {
            Assert.Equal(CallStatusType.Completed, i.Status);
            Assert.DoesNotContain("武器", i.ToString());
        });
    }

    [Fact]
    public async Task ListenerReloadUpdatesTheFollowingMatchWithoutBreakingHistory() {
        using var temp = new TemporaryDirectory();
        using var f = new RoutingFixture();
        using var receiver = new PostReceiver(RuntimeEnv.Create(temp.Root, new AppSetting()), f.Events, f.Match, f.Executor, f.Logger);
        var next = new Probe { Batch = [Template("{deck}")], Respond = _ => ReplyData.From("new") };
        var old = new Probe { Reload = () => f.Manager.Reload(Probe.Rules(), next) };
        f.Manager.Load(Probe.Rules(listen: true), old);
        await receiver.DispatchAsync(Request);
        Assert.Equal("new", Assert.Single(f.Sender.Sent).Text);
        Assert.Equal(Assert.Single(old.Calls).TraceId, next.Calls.First().TraceId);
        Assert.Equal([null, null, 2L], next.Calls.Last().Calls.Select(i => i.ParentId));
        await receiver.DispatchAsync(Request);
        Assert.NotEqual(old.Calls[0].TraceId, next.Calls.Last().TraceId);
    }

    [Fact]
    public async Task SuspendedInlineFinishesAndNestedLookupUsesLatestCatalog() {
        using var f = new RoutingFixture();
        var first = new Probe { Batch = [Template("{pause}")], Respond = _ => ReplyData.From("old") };
        var next = new Probe { Batch = [Template("{deck}")], Respond = _ => ReplyData.From("new") };
        var source = Probe.Rules();
        var pause = new InlineRule("pause", "test", typeof(Probe), typeof(Probe).GetMethod("Pause")!, first);
        f.Manager.Load(source with { InlineTable = [.. source.InlineTable, pause] }, first);
        var pending = f.Dispatch(Request);
        await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        f.Manager.Reload(source, next);
        first.Release.SetResult();
        await pending;
        await f.Dispatch(Request);
        Assert.Equal(["new", "new"], f.Sender.Sent.Select(s => s.Text));
        Assert.Equal(first.Calls[1].Current, next.Calls[0].Parent);
        Assert.Equal(first.Calls[1].TraceId, next.Calls[0].TraceId);
    }

    [Fact]
    public async Task StartAndListenerUseTheSameDefinitionAndBranchByActualEntry() {
        using var f = new RoutingFixture();
        var probe = new Probe { Batch = [new Reply(ReplyData.From("hello")) { Target = Request.Target }] };
        var source = Probe.Rules();
        var rule = source.MessageRuleTable.Single();
        var start = new EventBinding(EventType.Start, "test", rule.DeclaringType, rule.Method, probe);
        source = source with { EventTable = [start, start with { EventType = EventType.MessageReceived }] };
        var bound = ModuleSource.Prepare(source, probe, f.Renderer).Bundle;
        Assert.All(bound.EventTable, e => Assert.Same(bound.MessageRuleTable.Single().Handler.Definition, e.Handler.Definition));
        f.Manager.Load(source, probe);
        await f.Events.HandleEvent(EventType.Start);
        await f.Events.HandleEvent(EventType.MessageReceived, Request);
        await f.Dispatch(Request);
        Assert.Equal([EventType.Start, EventType.MessageReceived, null], probe.Calls.Select(c => c.EventType));
        Assert.All(probe.Calls, c => Assert.Null(c.Parent));
        Assert.Equal(["hello", "hello", "hello"], f.Sender.Sent.Select(s => s.Text));
    }

    [Fact]
    public async Task OnlyFrameworkFallbackRequiresImplicitResultAndPlainTextSkipsProviders() {
        int count = 0;
        var provider = new TestReplyProvider("test", 0, (_, _, _, _) => ++count == 1 ? null : "{name}");
        using var f = new RoutingFixture(null, provider);
        var data = new Reply(ReplyData.From(("name", "ok")));
        var probe = new Probe { Batch = [data, new("{player}"), data] };
        f.Manager.Load(Probe.Rules(), probe);
        await f.Dispatch(Request);
        Assert.Equal(2, count);
        Assert.Equal(["{player}", "ok"], f.Sender.Sent.Select(s => s.Text));
        Assert.Contains("MissingField", Assert.Single(f.Messages));
    }

    [Fact]
    public async Task ReusedDataIsEvaluatedPerPositionWithIndependentTargetsAndFeatureCopies() {
        var targets = new List<Target>();
        var provider = new TestReplyProvider("test", 1, (post, ctx, target, _) => {
            targets.Add(target);
            return "{0}{split}{RESULT}";
        });
        using var f = new RoutingFixture(null, provider);
        int count = 0;
        var shared = Template("{draw:x}") with { QuoteId = "quote" };
        shared.SetFeature("feature");
        var probe = new Probe {
            Batch = [shared, shared, shared with { Target = TestMessages.Direct().Target }],
            Respond = _ => ReplyData.From((++count).ToString())
        };
        f.Manager.Load(Probe.Rules("Strict"), probe);
        var request = Request;
        await f.Dispatch(request);
        Assert.Null(shared.Link);
        Assert.All(f.Sender.Sent.Take(4), item => Assert.Same(request.Link, item.Link));
        Assert.All(f.Sender.Sent.Skip(4), item => Assert.Null(item.Link));
        Assert.Equal(3, count);
        Assert.Equal([Request.Target, Request.Target, TestMessages.Direct().Target], targets);
        Assert.Equal(["1", "1", "2", "2", "3", "3"], f.Sender.Sent.Select(s => s.Text));
        Assert.Equal(["quote", null, "quote", null, "quote", null], f.Sender.Sent.Select(s => s.QuoteId));
        Assert.All(f.Sender.Sent, s => Assert.Equal("feature", s.GetFeature<string>()));
        Assert.All(probe.Calls.Skip(1), c => Assert.Equal(1, c.Parent!.Id));
        Assert.Throws<InvalidOperationException>(() => shared with { Text = "both" });
    }

    [Fact]
    public async Task AbortDiscardsOnlyThisReplyIncludingEarlierSplitsAndSkipsItsTail() {
        using var f = new RoutingFixture();
        int checks = 0, tails = 0;
        var shared = Template("前{split}{check}{tail}");
        var probe = new Probe {
            Batch = [shared, shared, shared],
            Respond = name => name == "tail" ? ReplyData.From($"尾{++tails}")
                : ++checks == 2 ? null : ReplyData.From($"中{checks}")
        };
        f.Manager.Load(Probe.Rules("Strict"), probe);
        await f.Dispatch(Request);
        Assert.Equal(["前", "中1尾1", "前", "中3尾2"], f.Sender.Sent.Select(s => s.Text));
        Assert.Equal(["Warn"], f.Diagnostics);
    }

    [Theory]
    [InlineData("Send")]
    [InlineData("Strict")]
    public async Task InvalidSingleResultsCannotExecuteOrLeakFields(string method) {
        using var f = new RoutingFixture();
        var probe = new Probe {
            Batch = [Template("{check}"), Template("{deck}"), Template("{draw:x}"), Template("{multi}")],
            Respond = name => name switch {
                "check" => ReplyData.From(),
                "deck" => ReplyData.From(("other", "x")),
                _ => ReplyData.Template("{tail}").With("other", "x")
            }
        };
        f.Manager.Load(Probe.Rules(method), probe);
        await f.Dispatch(Request);
        Assert.Equal(4, f.Messages.Count);
        Assert.All(f.Messages, m => Assert.Contains("InvalidInlineResult", m));
        Assert.Equal(5, probe.Calls.Count);
        if (method == "Strict")
            Assert.Empty(f.Sender.Sent);
        else
            Assert.Equal(["{check}", "{deck}", "{draw:x}", "{multi}"], f.Sender.Sent.Select(s => s.Text));
        f.Manager.Reload(Probe.Rules("Multi"));
        await f.Dispatch(Request);
        Assert.Equal("value", f.Sender.Sent.Last().Text);
    }

    [Fact]
    public async Task FieldOverridesServiceAndRawValuesNeverExecuteOrSplit() {
        using var f = new RoutingFixture();
        var data = ReplyData.Template("{player}/{deck}/{check}/{draw:x}").With("PLAYER", "").With("deck", "{tail}{split}");
        var probe = new Probe {
            Batch = [new(data), new("{check}(split)"), Template("{playerId}"), Template("{draw:raw}")],
            Respond = name => name == "check" ? ReplyData.From(("RESULT", "")) : ReplyData.From("{tail}{split}")
        };
        f.Manager.Load(Probe.Rules(), probe);
        await f.Dispatch(Request);
        Assert.Equal(["/{tail}{split}//{tail}{split}", "{check}(split)", "{playerId}", "{tail}{split}"],
            f.Sender.Sent.Select(r => r.Text));
        Assert.Equal(4, probe.Calls.Count);
        Assert.Throws<ArgumentException>(() => data.With("player", "x"));
        Assert.Throws<ArgumentException>(() => data.With("split", "x"));
    }

    [Fact]
    public async Task CyclesAndExceptionsKeepOriginalTokenAndRedactArguments() {
        using var f = new RoutingFixture();
        var probe = new Probe {
            Batch = [Template("{check}{check}{draw:secret}{tail}")],
            Respond = name => name switch {
                "check" => ReplyData.Template("{RESULT}"),
                "draw:secret" => throw new IOException("secret"),
                _ => ReplyData.Template("{TAIL}")
            }
        };
        f.Manager.Load(Probe.Rules(), probe);
        await f.Dispatch(Request);
        Assert.Equal("{RESULT}{RESULT}{draw:secret}{TAIL}", Assert.Single(f.Sender.Sent).Text);
        Assert.Equal(["Warn", "Error"], f.Diagnostics);
        Assert.All(f.Messages, m => Assert.DoesNotContain("secret", m));
        Assert.Equal(CallStatusType.Failed, probe.Calls[3].Current.Status);
        Assert.Equal("{player}{TAIL}", Assert.Single(await f.Renderer.ExpandAsync("{player}{%draw:x}", default)));
    }

    [Fact]
    public async Task TimerHasNoSourceAndPreflightsTheLastItemBeforeResolvingAnything() {
        var observed = new List<(Post?, Target)>();
        var provider = new TestReplyProvider("test", 0, (post, _, target, _) => {
            observed.Add((post, target));
            return null;
        });
        using var f = new RoutingFixture(null, provider);
        var first = Template("{player}{draw:x}") with { Target = Request.Target };
        var probe = new Probe { Batch = [first, Template("missing")] };
        var rules = Probe.Rules(timer: true);
        f.Manager.Load(rules, probe);
        var now = DateTimeOffset.Now.AddMinutes(1);
        await f.Timer.RunDueAsync(now);
        Assert.Empty(observed);
        Assert.Single(probe.Calls);
        Assert.Empty(f.Sender.Sent);
        probe.Batch = [first];
        f.Manager.Reload(rules);
        await f.Timer.RunDueAsync(now);
        Assert.Equal([(null, Request.Target)], observed);
        Assert.Equal(now.ToUniversalTime(), probe.Calls[1].Timer!.TriggeredAt);
        Assert.Equal(DispatchType.Timer, probe.Calls[2].RootType);
        Assert.Equal("{player}draw:x", Assert.Single(f.Sender.Sent).Text);
        probe.Batch = [first, new(ReplyData.From())];
        f.Manager.Reload(Probe.Rules("Strict"));
        await f.Dispatch(Request);
        Assert.Single(observed);
        Assert.Contains("MissingField", f.Messages.Last());
    }

    [Fact]
    public void UnloadedCatalogDoesNotStayAliveThroughAContext() {
        using var f = new RoutingFixture();
        var (catalog, context) = DispatchAndUnload(f);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(catalog.IsAlive);
        Assert.Equal(CallStatusType.Completed, context.Current.Status);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference, Context) DispatchAndUnload(RoutingFixture f) {
        var probe = new Probe { Batch = [Template("{deck}")] };
        f.Manager.Load(Probe.Rules(), probe);
        var reference = new WeakReference(f.Renderer.Catalog);
        var pending = f.Dispatch(Request);
        Assert.True(pending.IsCompletedSuccessfully);
        f.Manager.Unload("test");
        return (reference, probe.Calls.Last());
    }

    [Fact]
    public async Task InvalidReloadCannotReplaceBindingsOrDefinitions() {
        using var f = new RoutingFixture();
        var probe = new Probe { Batch = [new("ok")] };
        f.Manager.Load(Probe.Rules(), probe);
        foreach (var method in new[] { "BadPlan", "Invalid" })
            Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(Probe.Rules(method)));
        var rule = Probe.Rules().MessageRuleTable.Single();
        var conflict = typeof(Probe).GetMethods()
            .Where(m => m.Name == "Duplicate")
            .Select(m => rule with { Method = m })
            .ToArray();
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(Probe.Rules() with { MessageRuleTable = conflict }));
        await f.Dispatch(Request);
        Assert.Equal("ok", Assert.Single(f.Sender.Sent).Text);
    }

    [Fact]
    public async Task TimeoutAndExplicitCancellationStopTheBatchWithoutSendingEarlierText() {
        using var f = new RoutingFixture(new(TimeoutMs: 100));
        var probe = new Probe { Batch = [new("first"), Template("{wait}")] };
        f.Manager.Load(Probe.Rules(), probe);
        await f.Dispatch(Request);
        Assert.Contains("Timeout", Assert.Single(f.Messages));
        using var source = new CancellationTokenSource();
        var pending = f.Match.HandleMessageAsync(Request, f.Executor, source.Token);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
        Assert.Equal(CallStatusType.Cancelled, probe.Calls.Last().Current.Status);
        Assert.Empty(f.Sender.Sent);
        Assert.Single(f.Messages);
    }

    [Fact]
    public async Task BudgetBoundariesAreInclusiveAndSharedByTheBatch() {
        await Check(new(TemplateLength: 8), "12345678", "123456789");
        await Check(new(Depth: 2), "{check}", "{draw:a}");
        await Check(new(Nodes: 3), "a{check}", "a{check}b");
        await Check(new(Calls: 1), "{check}", "{check}{check}");
        await Check(new(OutputLength: 2), "ab", "abc");
        await Check(new(Segments: 2), "a{split}b", "a{split}b{split}");
        await Check(new(Calls: 1), "{check}", "{check}", repeat: true);

        async Task Check(RenderLimits limits, string valid, string invalid, bool repeat = false) {
            using var f = new RoutingFixture(limits);
            var probe = new Probe {
                Batch = [Template(valid)],
                Respond = name => name.StartsWith("draw:") ? ReplyData.Template("{" + name + "x}") : ReplyData.From("x")
            };
            f.Manager.Load(Probe.Rules(), probe);
            await f.Dispatch(Request);
            Assert.NotEmpty(f.Sender.Sent);
            Assert.Empty(f.Messages);
            f.Sender.Sent.Clear();
            probe.Batch = [new("first"), Template(invalid)];
            if (repeat)
                probe.Batch.Add(Template(invalid));
            await f.Dispatch(Request);
            Assert.Empty(f.Sender.Sent);
            Assert.Contains("LimitExceeded", Assert.Single(f.Messages));
        }
    }
}
