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
    public async Task BothHandlerKindsNormalizeSyncCompletedAndSuspendedReplies() {
        using var f = new RoutingFixture();
        await Check("text", new(HandlerReplyKind.Text, Text: "text"));
        await Check<string?>(null, default);
        await Check<Send?>(null, default);
        await Check<List<Send>?>(null, default);
        var send = new OneBotSend();
        var kook = new KookSend();
        await Check<Send>(send, new(HandlerReplyKind.SingleSend, Single: send));
        await Check(send, new(HandlerReplyKind.SingleSend, Single: send));
        await Check(kook, new(HandlerReplyKind.SingleSend, Single: kook));
        var list = new List<Send> { send, kook };
        var array = list.ToArray();
        await Check(list, new(HandlerReplyKind.SendBatch, Batch: list));
        await Check(array, new(HandlerReplyKind.SendBatch, Batch: array));
        await Check<IReadOnlyList<Send>>(list, new(HandlerReplyKind.SendBatch, Batch: list));
        var immutable = list.ToImmutableArray();
        await Check(immutable, new(HandlerReplyKind.SendBatch, Batch: immutable));

        async Task Check<T>(T value, HandlerReply expected) {
            var type = typeof(Replies<T>);
            foreach (var name in new[] { "Sync", "ViaTask", "ViaValueTask" }) {
                var method = type.GetMethod(name)!;
                var rule = f.Rule("test") with { DeclaringType = type, Method = method };
                var binding = new EventBinding(AllType.Post, "test", type, method, DIModuleActivator.Default);
                var bundle = f.Source("test", rule) with { EventTable = [binding] };
                var prepared = ModuleSource.Prepare(bundle, DIModuleActivator.Default).Bundle;
                CompiledHandler[] handlers = [
                    prepared.MessageRuleTable.Single().Handler.Invoker,
                    prepared.EventTable.Single().Handler.Invoker
                ];
                foreach (var invoke in handlers) {
                    var service = new Replies<T>(value);
                    var pending = invoke(service, new Post(), default);
                    Assert.Equal(name == "Sync", pending.IsCompleted);
                    service.Release.SetResult(value);
                    Assert.Equal(expected, await pending);
                    var completed = invoke(service, new Post(), default);
                    Assert.True(completed.IsCompletedSuccessfully);
                    Assert.Equal(expected, await completed);
                }
            }
        }
    }

    private sealed class Signatures {
        public void Empty() { }
        public void PostOnly(Post post) => Assert.NotNull(post);
        public void Group(GroupMsg post) { }
        public void Private(PrivateMsg post) { }
        public void Message(BaseMsg post) { }
        public void Recall(GroupRecallNotice post) { }
        public void Notice(BaseNotice post) { }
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
        public void ByOut(out Post post) => post = new();
        public void ByIn(in Post post) { }
        public static void Static() { }
        public void Generic<T>() { }
        public async void AsyncVoid() => await Task.Yield();
        public int Number() => 1;
        public Task<int> TaskNumber() => Task.FromResult(1);
        public ValueTask<object> Unknown() => new(new object());
        public IEnumerable<Send> Enumerable() => [];
        public Send Single() => new();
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
    [InlineData("Group", "BaseMsg")]
    [InlineData("Private", "BaseMsg")]
    [InlineData("Recall", "BaseMsg")]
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
    public void EveryDispatchableEventDeclaresItsParameterAndOnlyStartDefaultsToPost() {
        foreach (var eventType in Enum.GetValues<AllType>().Where(type => type != AllType.None)) {
            var parameter = eventType.GetEventParameter();
            Assert.True(parameter is not null, $"事件 {eventType} 缺少参数声明");
            Assert.Equal(eventType == AllType.Start, parameter.DefaultPost);
            if (parameter.DefaultPost)
                Assert.Equal(typeof(Post), parameter.Type);
        }
    }

    [Theory]
    [InlineData(AllType.None)]
    [InlineData((AllType)999)]
    public void UnmappedEventsFailPreparationWithBindingLocation(AllType eventType) {
        Assert.Null(eventType.GetEventParameter());
        using var f = new RoutingFixture();
        var binding = new EventBinding(eventType, "test", Module, Method("Empty"), DIModuleActivator.Default);
        var bundle = f.Source("plugin") with { EventTable = [binding] };
        var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(bundle));
        Assert.Contains($"plugin / {Module.FullName}.Empty", error.Message);
        Assert.Contains(eventType.ToString(), error.Message);
        Assert.Empty(f.Manager.LoadedSourceTable);
    }

    [Fact]
    public void RepeatedMethodsStillValidateEachScopeAndPreviouslyBoundInput() {
        using var f = new RoutingFixture();
        var group = f.Rule("group", scope: ChatScope.Group) with { DeclaringType = Module, Method = Method("Group") };
        var invalid = group with { Scope = ChatScope.Private, PatternTable = ["other"] };
        var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("test", group, invalid)));
        Assert.Contains(nameof(PrivateMsg), error.Message);
        f.Manager.Load(f.Source("test", group));
        Assert.True(f.Match.TryMatchMessage("group", out var original));
        var changed = original.Rule with { Scope = ChatScope.Both };
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("test", changed)));
        Assert.True(f.Match.TryMatchMessage("group", out var retained));
        Assert.Same(original.Rule.Handler, retained.Rule.Handler);
    }

    [Fact]
    public async Task StartAndPostOnTheSameMethodHandleNullArgumentsIndependently() {
        using var f = new RoutingFixture();
        var start = new EventBinding(AllType.Start, "test", Module, Method("PostOnly"), DIModuleActivator.Default);
        var bundle = f.Source("test") with { EventTable = [start, start with { EventType = AllType.Post }] };
        var bindings = ModuleSource.Prepare(bundle, DIModuleActivator.Default).Bundle.EventTable;
        var module = new Signatures();
        await bindings[0].Handler.Invoker(module, null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await bindings[1].Handler.Invoker(module, null, default));
    }

    [Fact]
    public async Task MessageAndEventParametersMustAcceptTheirDispatchTypes() {
        using var f = new RoutingFixture();
        var module = new Signatures();
        var group = Message("Group", ChatScope.Group);
        var direct = Message("Private", ChatScope.Private);
        await group(module, new GroupMsg(), default);
        await direct(module, new PrivateMsg(), default);
        await Message("Message", ChatScope.Both)(module, new PrivateMsg(), default);
        Assert.Throws<InvalidOperationException>(() => Message("Private", ChatScope.Group));
        Assert.Throws<InvalidOperationException>(() => Message("Group", ChatScope.Private));
        Assert.Throws<InvalidOperationException>(() => Event("Recall", AllType.FriendRecall));
        Assert.Throws<InvalidOperationException>(() => Event("Private", AllType.Msg));
        Assert.Throws<InvalidOperationException>(() => Event("Notice", AllType.Post));
        await Event("Recall", AllType.GroupRecall)(module, new GroupRecallNotice(), default);
        await Event("Notice", AllType.GroupRecall)(module, new GroupRecallNotice(), default);
        await Event("PostOnly", AllType.Start)(module, null, default);
        await Event("Empty", AllType.Start)(module, null, default);
        foreach (var eventType in Enum.GetValues<AllType>().Where(t => t != AllType.None))
            Event("PostOnly", eventType);

        CompiledHandler Message(string name, ChatScope scope) {
            var rule = f.Rule("test", scope: scope) with { DeclaringType = Module, Method = Method(name) };
            var source = ModuleSource.Prepare(f.Source("test", rule), DIModuleActivator.Default);
            return source.Bundle.MessageRuleTable.Single().Handler.Invoker;
        }

        CompiledHandler Event(string name, AllType type) {
            var binding = new EventBinding(type, "test", Module, Method(name), DIModuleActivator.Default);
            var bundle = f.Source("test") with { EventTable = [binding] };
            var source = ModuleSource.Prepare(bundle, DIModuleActivator.Default);
            return source.Bundle.EventTable.Single().Handler.Invoker;
        }
    }

    [Fact]
    public async Task NoReplyAndInnerServiceAdaptersHandleTokensAndNullResults() {
        var module = new Signatures();
        using var cancellation = new CancellationTokenSource();
        foreach (var name in new[] { "Empty", "Nothing", "Done", "PostOnly" }) {
            var invoke = ModuleMethodInvoker.CompileHandler("test", Module, Method(name), typeof(BaseMsg));
            Assert.Equal(default, await invoke(module, new GroupMsg(), default));
            var tick = ModuleMethodInvoker.CompileScheduleHandler("test", Module, Method(name));
            await tick(module, null, default);
        }
        Assert.Equal("value", await Expand("Inner"));
        Assert.Equal("", await Expand("NullText"));
        Assert.Equal("True", await Expand("WithToken"));

        ValueTask<string> Expand(string name) =>
            ModuleMethodInvoker.CompileInnerService("test", Module, Method(name))(module, "value", cancellation.Token);
    }

    [Fact]
    public async Task InvalidSignaturesInAnyPreparationStageLeaveEveryOldBindingUsable() {
        using var f = new RoutingFixture();
        var interval = f.Bundle.TimerTable.Single(t => !t.IsClock);
        f.Manager.Load(f.Bundle with { TimerTable = [interval] });
        var next = f.Source("builtin", f.Rule("replacement"));
        foreach (var name in new[] { "PostOnly", "Nothing", "Empty", "Single" })
            Reject(next with { InnerServiceTable = [new("new:", "", Module, Method(name), DIModuleActivator.Default)] }, name);
        foreach (var name in new[] { "Recall", "Number", "AsyncVoid" })
            Reject(next with { EventTable = [new(AllType.Start, "", Module, Method(name), DIModuleActivator.Default)] }, name);
        foreach (var name in new[] { "Group", "Inner", "Single", "NullText", "AsyncVoid" })
            Reject(next with { TimerTable = [interval with { DeclaringType = Module, Method = Method(name) }] }, name);

        Assert.False(f.Match.TryMatchMessage("replacement", out _));
        await f.Events.HandleGroupMessage(new GroupMsg { Msg = "echo" });
        await f.Events.HandleEvent(AllType.Start, new Post());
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
