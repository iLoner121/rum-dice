using System.Collections.Immutable;
using System.Reflection;
using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class ModuleInvocationTests {
    private sealed class Replies<T>(T value) {
        public TaskCompletionSource<T> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public T Sync() => value;
        public Task<T> ViaTask() => Release.Task;
        public ValueTask<T> ViaValueTask() => new(Release.Task);
    }

    [Fact]
    public async Task MessageAndEventMethodsNormalizeSyncCompletedAndSuspendedActions() {
        using var f = new RoutingFixture();
        await Check("text", [new Reply { Text = "text" }]);
        await Check<string?>(null, []);
        await Check<Reply?>(null, []);
        await Check<List<Reply>?>(null, []);
        var send = TestMessages.ToGroup("test");
        var kook = new Reply { Text = "kook" };
        await Check(send, [send]);
        await Check<BotAction>(kook, [kook]);
        var list = new List<Reply> { send, kook };
        await Check(list, list);
        await Check(list.ToArray(), list);
        await Check<IReadOnlyList<Reply>>(list, list);
        await Check(list.ToImmutableArray(), list);
        await Check<BotAction[]>([send, kook], list);
        await Check<IReadOnlyList<BotAction>>(list, list);

        async Task Check<T>(T value, IReadOnlyList<BotAction> expected) {
            var type = typeof(Replies<T>);
            foreach (var name in new[] { "Sync", "ViaTask", "ViaValueTask" }) {
                var method = type.GetMethod(name)!;
                var rule = f.Rule("test") with { DeclaringType = type, Method = method };
                var binding = new EventBinding(EventType.MessageReceived, "test", type, method, DIModuleActivator.Default);
                var bundle = f.Source("test", rule) with { EventTable = [binding] };
                var prepared = ModuleSource.Prepare(bundle, DIModuleActivator.Default).Bundle;
                CompiledHandler[] handlers = [
                    prepared.MessageRuleTable.Single().Handler.Invoker,
                    prepared.EventTable.Single().Handler.Invoker
                ];
                foreach (var invoke in handlers) {
                    var service = new Replies<T>(value);
                    var pending = invoke(service, TestMessages.Group(), default);
                    Assert.Equal(name == "Sync", pending.IsCompleted);
                    service.Release.SetResult(value);
                    Assert.Equal(expected, await pending);
                    var completed = invoke(service, TestMessages.Group(), default);
                    Assert.True(completed.IsCompletedSuccessfully);
                    Assert.Equal(expected, await completed);
                }
            }
        }
    }

    private sealed class Signatures {
        public void Empty() { }
        public void PostOnly(Post post) => Assert.NotNull(post);
        public void Group(Message post) { }
        public void Private(Message post) { }
        public void Message(Message post) { }
        public void Recall(Notice post) { }
        public void Notice(Notice post) { }
        public string Inner(string name) => name;
        public Task<string?> NullText() => Task.FromResult<string?>(null);
        public ValueTask<string> WithToken(CancellationToken token) => new(token.CanBeCanceled.ToString());
        public Task Nothing() => Task.CompletedTask;
        public ValueTask Done() => ValueTask.CompletedTask;
        public void Object(object argument) { }
        public void TwoPosts(Post a, Post b) { }
        public void TooMany(Post a, Post b, CancellationToken token) { }
        public void WrongOrder(CancellationToken token, Post post) { }
        public void Duplicate(CancellationToken first, CancellationToken second) { }
        public void ByRef(ref Post post) { }
        public void ByOut(out Post post) => post = TestMessages.Group();
        public void ByIn(in Post post) { }
        public static void Static() { }
        public void Generic<T>() { }
        public async void AsyncVoid() => await Task.Yield();
        public int Number() => 1;
        public Task<int> TaskNumber() => Task.FromResult(1);
        public ValueTask<object> Unknown() => new(new object());
        public IEnumerable<Reply> Enumerable() => [];
        public Reply Single() => TestMessages.ToGroup("test");
    }

    private static readonly Type Module = typeof(Signatures);
    private static MethodInfo Method(string name) => Module.GetMethod(name)!;

    [Theory]
    [InlineData("Object", "Object")]
    [InlineData("TwoPosts", "第二个")]
    [InlineData("TooMany", "最多")]
    [InlineData("WrongOrder", "CancellationToken")]
    [InlineData("Duplicate", "CancellationToken")]
    [InlineData("ByRef", "ref")]
    [InlineData("ByOut", "out")]
    [InlineData("ByIn", "in")]
    [InlineData("Static", "静态")]
    [InlineData("Generic", "泛型")]
    [InlineData("AsyncVoid", "async void")]
    [InlineData("Number", "返回类型")]
    [InlineData("TaskNumber", "返回类型")]
    [InlineData("Unknown", "返回类型")]
    [InlineData("Enumerable", "返回类型")]
    [InlineData("Recall", "Message")]
    public void InvalidMessageMethodsIdentifySourceAndSignatureBeforePublication(string name, string reason) {
        using var f = new RoutingFixture();
        var rule = f.Rule("bad") with { DeclaringType = Module, Method = Method(name) };
        var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("plugin", rule)));
        Assert.Contains($"plugin / {Module.FullName}.{name}", error.Message);
        Assert.Contains(reason, error.Message);
        Assert.Empty(f.Manager.LoadedSourceTable);
    }

    [Fact]
    public void WrongModuleOrMissingMetadataIncludesKnownLocation() {
        using var f = new RoutingFixture();
        var rule = f.Rule("bad");
        foreach (var invalid in new[] {
            rule with { Method = null! }, rule with { DeclaringType = null! }, rule with { Method = Method("Empty") }
        }) {
            var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("missing", invalid)));
            Assert.Contains("missing", error.Message);
            if (invalid.Method is not null)
                Assert.Contains(invalid.Method.Name, error.Message);
            if (invalid.DeclaringType is not null)
                Assert.Contains(invalid.DeclaringType.FullName!, error.Message);
        }
    }

    [Theory]
    [InlineData((ChatScope)0)]
    [InlineData(ChatScope.Group | (ChatScope)4)]
    public void PriorityGroupRejectsInvalidScopeBeforeHandlerCompilation(ChatScope scope) {
        using var f = new RoutingFixture();
        var rule = f.Rule("test", scope: scope) with { DeclaringType = Module, Method = Method("Group") };
        var group = new[] { rule }.GroupBy(r => r.Priority).Single();
        var error = Assert.Throws<InvalidOperationException>(() => new PriorityGroup(group));
        Assert.Contains("聊天范围无效", error.Message);
        var loadError = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("plugin", rule)));
        Assert.Contains("聊天范围无效", loadError.Message);
        Assert.Contains($"plugin / {Module.FullName}.Group", loadError.Message);
    }

    [Fact]
    public void EventParametersDistinguishStartupFromIncomingMessages() {
        Assert.Equal(100, EventType.Start.Value);
        Assert.Null(EventType.Start.ParameterType);
        Assert.Equal(nameof(EventType.MessageReceived), EventType.MessageReceived.Name);
        Assert.Equal(typeof(Message), EventType.MessageReceived.ParameterType);
    }

    [Theory]
    [InlineData(EventType.None, "None")]
    [InlineData((EventType)999, null)]
    public void UnmappedEventsFailPreparationWithBindingLocation(EventType eventType, string? name) {
        Assert.Equal(name, eventType.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => eventType.ParameterType);
        using var f = new RoutingFixture();
        var binding = new EventBinding(eventType, "test", Module, Method("Empty"), DIModuleActivator.Default);
        var bundle = f.Source("plugin") with { EventTable = [binding] };
        var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(bundle));
        Assert.Contains($"plugin / {Module.FullName}.Empty", error.Message);
        Assert.Contains(eventType.ToString(), error.Message);
        Assert.Empty(f.Manager.LoadedSourceTable);
    }

    [Fact]
    public void OneMethodMustSatisfyEveryAttributeBeforePublication() {
        using var f = new RoutingFixture();
        var rule = f.Rule("group", scope: ChatScope.Group) with { DeclaringType = Module, Method = Method("Group") };
        var other = rule with { Scope = ChatScope.Private, PatternTable = ["other"] };
        f.Manager.Load(f.Source("test", rule, other));
        Assert.True(f.Match.TryMatchMessage("group", out var original));
        var invalid = new EventBinding(EventType.Start, "test", Module, rule.Method, DIModuleActivator.Default);
        var replacement = f.Source("test", original.Rule) with { EventTable = [invalid] };
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(replacement));
        Assert.True(f.Match.TryMatchMessage("group", out var retained));
        Assert.Same(original.Rule.Handler, retained.Rule.Handler);
        Assert.True(f.Match.TryMatchMessage("other", out _));
    }

    [Fact]
    public async Task CommandsAndInlineExpressionsCanShareATokenOnlyMethod() {
        using var f = new RoutingFixture();
        var method = Method("WithToken");
        var rule = f.Rule("value") with { DeclaringType = Module, Method = method };
        var inline = new InlineRule("value", "test", Module, method, DIModuleActivator.Default);
        var source = f.Source("test", rule) with { InlineTable = [inline] };
        var bound = ModuleSource.Prepare(source, DIModuleActivator.Default).Bundle;
        var service = new Signatures();
        var token = new CancellationToken(true);
        var result = await bound.MessageRuleTable.Single().Handler.Invoker(service, TestMessages.Group(), token);
        var send = Assert.IsType<Reply>(Assert.Single(result));
        Assert.Equal("True", send.Text);
        Assert.Equal(send.Text, await bound.InlineTable.Single().Handler.Invoker(service, "value", token));
    }

    [Fact]
    public async Task NoReplyAndInlineAdaptersHandleTokensAndNullResults() {
        var module = new Signatures();
        using var cancellation = new CancellationTokenSource();
        foreach (var name in new[] { "Empty", "Nothing", "Done" }) {
            var invoke = ModuleMethodInvoker.CompileHandler("test", Module, Method(name), typeof(Message));
            Assert.Empty(await invoke(module, TestMessages.Group(), default));
            var tick = ModuleMethodInvoker.CompileHandler("test", Module, Method(name), null);
            Assert.Empty(await tick(module, null, default));
        }
        Assert.Equal("value", await Expand("Inner"));
        Assert.Equal("", await Expand("NullText"));
        Assert.Equal("True", await Expand("WithToken"));

        ValueTask<string> Expand(string name) =>
            ModuleMethodInvoker.CompileInline("test", Module, Method(name))(module, "value", cancellation.Token);
    }

    [Fact]
    public async Task InvalidSignaturesInAnyPreparationStageLeaveEveryOldBindingUsable() {
        using var f = new RoutingFixture();
        var interval = f.Bundle.TimerTable.Single(t => !t.IsClock);
        f.Manager.Load(f.Bundle with { TimerTable = [interval] });
        var next = f.Source("builtin", f.Rule("replacement"));
        foreach (var name in new[] { "PostOnly", "Nothing", "Empty", "Single" })
            Reject(next with { InlineTable = [new("new:", "", Module, Method(name), DIModuleActivator.Default)] }, name);
        foreach (var name in new[] { "Recall", "Number", "AsyncVoid" })
            Reject(next with { EventTable = [new(EventType.MessageReceived, "", Module, Method(name), DIModuleActivator.Default)] }, name);
        foreach (var name in new[] { "Group", "Inner", "Number", "NullText", "AsyncVoid" })
            Reject(next with { TimerTable = [interval with { DeclaringType = Module, Method = Method(name) }] }, name);

        Assert.False(f.Match.TryMatchMessage("replacement", out _));
        await f.Dispatch(TestMessages.Group("echo"));
        await f.Events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        Assert.Equal(["pong", "pong", "greeting"], f.Sender.Sent.Select(item => item.Text));
        Assert.Equal("value(draw:x)", await f.Processor.ExpandAsync("{draw:x}"));
        await f.Timer.RunDueAsync(DateTimeOffset.Now.AddMinutes(2));
        Assert.Equal(["tick"], f.Log.Calls);
        Assert.Empty(f.Diagnostics);

        void Reject(ModuleBundle invalid, string name) {
            var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(invalid));
            Assert.Contains($"builtin / {Module.FullName}.{name}", error.Message);
        }
    }
}
