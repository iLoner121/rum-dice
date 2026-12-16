using RumDice.Core;
using RumDice.Framework;
using RumDice.Module;
using Xunit;

namespace RumDice.Tests;

public sealed class RoutingTests {
    [Theory]
    [InlineData("echo")]
    [InlineData(" 前缀 say something\t后缀  ")]
    [InlineData("\tSAY HELLO ")]
    public async Task MultipleAttributesAndPhrasesResolveRealMethodWithoutChangingMessage(string input) {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        Assert.True(f.Match.TryMatchMessage(input, out var match));
        Assert.Equal(typeof(EchoModule).GetMethod(nameof(EchoModule.Echo)), match.Rule.Method);
        Assert.Equal(7, match.Rule.Priority);
        Assert.Equal(ChatScope.Group, match.Rule.Scope);
        var post = TestMessages.Group(input);
        await f.Dispatch(TestMessages.Direct(input));
        Assert.Empty(f.Sender.Sent);
        await f.Dispatch(post);
        var send = Assert.Single(f.Sender.Sent);
        Assert.Equal("pong", send.Text);
        Assert.Same(post.Target, send.Target);
        Assert.Equal(input, post.Text);
        Assert.Equal(1, f.Log.Disposed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t")]
    [InlineData("unknown")]
    [InlineData("echo extra")]
    [InlineData("hello")]
    [InlineData("say")]
    [InlineData("Xsay something")]
    [InlineData("checkmate")]
    [InlineData(".check123")]
    [InlineData("。checkx")]
    [InlineData("roll20")]
    public void NonmatchingInputDoesNotResolve(string? input) {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        Assert.False(f.Match.TryMatchMessage(input, out _));
    }

    [Theory]
    [InlineData(".r1d100", ".r")]
    [InlineData("。R1d100", "。R")]
    [InlineData(".Roll1d20", ".Roll")]
    [InlineData("r", "r")]
    [InlineData("roll\t20", "roll")]
    [InlineData(".check", ".check")]
    [InlineData("。check\u3000abc", "。check")]
    [InlineData("check name", "check")]
    public async Task ExpandedCommandMatchesRespectBoundariesAndLongestPrefix(string input, string prefix) {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        Assert.True(f.Match.TryMatchMessage(input, out var result));
        Assert.Equal(prefix, result.MatchedText);
        if (result.Rule.Method.Name == nameof(EchoModule.Roll)) {
            Assert.Equal(int.MinValue, result.Rule.Priority);
            Assert.Equal(ChatScope.Both, result.Rule.Scope);
            await f.Dispatch(TestMessages.Direct(input));
            Assert.Equal("rolled", Assert.Single(f.Sender.Sent).Text);
        }
    }

    [Fact]
    public async Task OneMethodCanAnswerACommandAndExpandAnInlineExpression() {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        await f.Dispatch(TestMessages.Direct(".roll"));
        Assert.Equal("rolled", Assert.Single(f.Sender.Sent).Text);
        Assert.Equal("result=rolled", await f.Processor.ExpandAsync("result={roll}"));
        Assert.Single(f.Sender.Sent);
    }

    [Fact]
    public async Task EventBroadcastAndInlineResolveAndDisposeEachHandlerSeparately() {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        var post = TestMessages.Group();
        await f.Events.HandleEvent(EventType.Start);
        Assert.Equal(["tick"], f.Log.Calls);
        Assert.Equal(1, f.Log.Disposed);
        Assert.Empty(f.Sender.Sent);
        await f.Events.HandleEvent(EventType.MessageReceived, post);
        Assert.Equal(["pong", "greeting"], f.Sender.Sent.Select(s => s.Text));
        Assert.All(f.Sender.Sent, item => Assert.Same(post.Target, item.Target));
        Assert.Equal(3, f.Log.Disposed);
        Assert.True(f.Match.TryMatchInline("DRAW:Special:x", out var rule));
        Assert.Equal("draw:special:", rule.Prefix);
        Assert.Equal("value(draw:a+b)(split)", f.Processor.Expand("{draw:a+b}{split}"));
        Assert.Equal(4, f.Log.Disposed);
        Assert.Empty(f.Diagnostics);
    }

    [Theory]
    [InlineData(".drawA", nameof(DeckManager.DrawCard), ChatScope.Private)]
    [InlineData("draw A", nameof(DeckManager.DrawCard), ChatScope.Group)]
    [InlineData("deck", nameof(DeckManager.DeckList), ChatScope.Group)]
    [InlineData("牌堆", nameof(DeckManager.DeckList), ChatScope.Private)]
    [InlineData("help 显示牌堆", nameof(DeckManager.DeckList), ChatScope.Group)]
    [InlineData("decklist now", nameof(DeckManager.DeckList), ChatScope.Group)]
    [InlineData("。echo ok", nameof(Example.TestEcho), ChatScope.Private)]
    [InlineData(".prefixtA", nameof(Example.TestKeyWord1), ChatScope.Private)]
    [InlineData(".PrefixTest", nameof(Example.TestKeyWord2), ChatScope.Group)]
    [InlineData("replytest", nameof(Example.TestKeyWord3), ChatScope.Private)]
    [InlineData("德洛莉丝!", nameof(Example.TestDolores), ChatScope.Group)]
    [InlineData("德洛莉丝！", null, ChatScope.Private)]
    [InlineData(".CharacterList", nameof(CharacterManager.ShowCharacterList), ChatScope.Group)]
    [InlineData("A.CharacterChange", nameof(CharacterManager.CharacterChange), ChatScope.Group)]
    [InlineData("A.CharacterChange", null, ChatScope.Private)]
    public void BuiltinDeclarationsFollowDesign(string message, string? method, ChatScope scope) {
        using var f = new RoutingFixture();
        f.Manager.Load(ModuleScanner.Scan("builtin", [typeof(DeckManager).Assembly]).Bundle);
        bool matched = f.Match.TryMatchMessage(message, out var result, r => (r.Scope & scope) != 0);
        Assert.Equal(method, matched ? result.Rule.Method.Name : null);
    }
}
