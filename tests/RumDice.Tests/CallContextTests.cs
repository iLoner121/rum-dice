using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class CallContextTests {
    [Fact]
    public void ExtraIsReadOnceAndDoesNotLeakToSiblingCallsOrHistory() {
        var history = new CallHistory(DispatchType.Message, 2);
        var extra = new Dictionary<string, object?> {
            [nameof(Call.InlineName)] = "draw:",
            [nameof(Context.InlineExpression)] = "draw:secret"
        };
        var first = history.Enter(CallType.Inline, "draw", extra);
        extra.Clear();
        var next = history.Enter(CallType.Inline, "draw");
        Assert.Equal("draw:secret", first.InlineExpression);
        Assert.Equal("draw:", first.Current.InlineName);
        Assert.Null(next.InlineExpression);
        Assert.Null(next.Current.InlineName);
        Assert.DoesNotContain("secret", first.Current.ToString());
    }

    [Fact]
    public async Task ConcurrentSiblingsRetainTheirParentsAndFrozenHistoryAfterTruncation() {
        var history = new CallHistory(DispatchType.Message, 2);
        history.Enter(CallType.Event, "listener").Finish(CallStatusType.Completed);
        var root = history.Enter(CallType.MessageMatch, "command");
        Context EnterChild(Context parent) => history.Enter(CallType.Inline, "same", parent: parent);
        var before = root.Calls;
        root.Finish(CallStatusType.Completed);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Branch();
        await ready.Task;
        var siblings = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => {
            var child = EnterChild(root);
            child.Finish(CallStatusType.Completed);
            return child;
        })));
        release.SetResult();
        var last = await first;
        Assert.Equal(CallStatusType.Running, before[1].Status);
        Assert.Equal(CallStatusType.Completed, root.Current.Status);
        Assert.True(last.IsTruncated);
        Assert.Equal(3, last.Parent!.Id);
        Assert.Equal([1L, 2L, 3L, 36L], last.Calls.Select(i => i.Id));
        Assert.True(last.TryGetCall(3, out var parent));
        Assert.Equal(root.Current.Id, parent!.ParentId);
        Assert.False(last.TryGetCall(4, out _));
        Assert.Equal(32, siblings.Select(c => c.Current.Id).Distinct().Count());
        Assert.All(siblings, c => Assert.Equal(root.Current, c.Parent));
        Assert.Equal(2, root.Calls.Count);
        Assert.Throws<ArgumentException>(() => new CallHistory(DispatchType.Message, 2).Enter(CallType.Inline, "same", parent: root));

        async Task<Context> Branch() {
            var child = EnterChild(root);
            ready.SetResult();
            await release.Task;
            return EnterChild(child);
        }
    }

    [Theory]
    [InlineData("{x")]
    [InlineData("}")]
    [InlineData("{x:{y}}")]
    [InlineData("{ x}")]
    [InlineData("{x\n}")]
    [InlineData("{}")]
    [InlineData("{%draw:x}")]
    [InlineData("{-1}")]
    [InlineData("{2147483648}")]
    public void MalformedTokensReportAnOffset(string text) {
        Assert.False(TemplateParser.TryParse(text, out _, out var offset));
        Assert.InRange(offset, 0, text.Length - 1);
    }

    [Fact]
    public async Task EscapesAndOrdinaryNamesDoNotMatchPartialServicePrefixes() {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        Assert.Equal("{roll} rolled {rollId} value(Draw:Special:X)", Assert.Single(await f.Renderer.ExpandAsync("{{roll}} {roll} {rollId} {Draw:Special:X}", default)));
        Assert.Equal(2, f.Log.Disposed);
    }
}
