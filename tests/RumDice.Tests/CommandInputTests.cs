using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class CommandInputTests {
    private sealed class Probe : IModuleActivator {
        public object Resolve(IServiceProvider provider, Type type) => this;
        public CommandInput Input { get; private set; }
        public Post? Source { get; private set; }
        public Context? Call { get; private set; }
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<string> Capture(Post source, CommandInput input, Context context, CancellationToken token) {
            Source = source;
            Call = context;
            await Resume.Task.WaitAsync(token);
            Input = input;
            return input.Alias;
        }

        public string Only(CommandInput cmd) => cmd.RawArguments.ToString();
        public void Duplicate(CommandInput a, CommandInput b) { }
        public void Nullable(CommandInput? cmd) { }
        public void ByRef(in CommandInput cmd) { }
    }

    private static MessageRule Command(string method = "Capture") =>
        new("probe", typeof(Probe), typeof(Probe).GetMethod(method)!, DIModuleActivator.Default, 1,
            ChatScope.Both, MessageMatchType.Prefix, [".r", "。RoLL", ".🎲"]) { CommandForm = CommandForm.Marked };

    [Theory]
    [InlineData("  。rOLL  2d6+3  ", "。rOLL", "RoLL", '。', "  2d6+3  ")]
    [InlineData(".r1d100", ".r", "r", '.', "1d100")]
    [InlineData("\t.🎲🎲\n", ".🎲", "🎲", '.', "🎲\n")]
    [InlineData(".R", ".R", "r", '.', "")]
    [InlineData("EcHo\t echo  Hi", "EcHo", "echo", null, "\t echo  Hi")]
    public async Task InputUsesWinningSpellingAndOriginalText(string text, string matched, string alias,
        char? prefix, string raw) {
        using var f = new RoutingFixture();
        var probe = new Probe();
        probe.Resume.SetResult();
        var bare = Command() with { PatternTable = ["echo"], CommandForm = CommandForm.Bare, WholeWord = true };
        f.Manager.Load(f.Source("probe", Command(), bare), probe);
        var message = new Message(new Connection("qq", Platform.QQ, "100"), DateTimeOffset.UnixEpoch,
            "12", new Sender("7", "name"), ScopeChain.Single(new Scope(ScopeType.Direct, "7")), text,
            "private", "7") { RawText = "@bot ignored" };
        await f.Dispatch(message);
        Assert.Same(message, probe.Source);
        Assert.Equal(matched, probe.Call!.Match!.MatchedText);
        Assert.Equal(matched, probe.Input.MatchedText);
        Assert.Equal(prefix, probe.Input.Prefix);
        Assert.Equal(alias, probe.Input.Alias);
        Assert.Equal(raw, probe.Input.RawArguments.ToString());
        Assert.Equal(raw.Trim(), probe.Input.Arguments.ToString());
        Assert.Equal(alias, Assert.Single(f.Sender.Sent).Text);
        Assert.DoesNotContain(matched, probe.Call.Match.ToString());
    }

    [Fact]
    public async Task RejectedLongerPrefixUsesTheWinningCommandsMetadata() {
        using var f = new RoutingFixture();
        var probe = new Probe();
        probe.Resume.SetResult();
        var longer = Command() with { PatternTable = [".roll"], WholeWord = true, CaseSensitive = true };
        f.Manager.Load(f.Source("probe", Command(), longer), probe);
        await f.Dispatch(TestMessages.Direct(".roll20"));
        Assert.Equal("r", probe.Input.Alias);
        Assert.Equal("oll20", probe.Input.RawArguments.ToString());
        await f.Dispatch(TestMessages.Direct(".roll 20"));
        Assert.Equal("roll", probe.Input.Alias);
        await f.Dispatch(TestMessages.Direct(".ROLL 20"));
        Assert.Equal("r", probe.Input.Alias);
    }

    [Fact]
    public async Task SuspendedCommandKeepsItsOriginalAliasAndSourceAcrossReload() {
        using var f = new RoutingFixture();
        var old = new Probe();
        var next = new Probe();
        next.Resume.SetResult();
        f.Manager.Load(f.Source("probe", Command()), old);
        var pending = f.Dispatch(TestMessages.Direct(".R old"));
        Assert.NotNull(old.Call);
        f.Manager.Reload(f.Source("probe", Command() with { PatternTable = [".R"] }), next);
        await f.Dispatch(TestMessages.Direct(".r new"));
        old.Resume.SetResult();
        await pending;
        Assert.Equal(" old", old.Input.RawArguments.ToString());
        Assert.Equal(" new", next.Input.RawArguments.ToString());
        Assert.Equal(["R", "r"], f.Sender.Sent.Select(reply => reply.Text));
        Assert.NotEqual(old.Call.TraceId, next.Call!.TraceId);
    }

    [Fact]
    public async Task CancelledCommandDoesNotReply() {
        using var f = new RoutingFixture();
        using var source = new CancellationTokenSource();
        var probe = new Probe();
        f.Manager.Load(f.Source("probe", Command()), probe);
        var pending = f.Match.HandleMessageAsync(TestMessages.Direct(".r private"), f.Executor, source.Token);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
        Assert.Equal(CallStatusType.Cancelled, probe.Call!.Current.Status);
        Assert.Empty(f.Sender.Sent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrdinaryPrefixCannotReuseCommandBinding(bool commandFirst) {
        using var f = new RoutingFixture();
        var rule = Command("Only");
        var plain = rule with { CommandForm = CommandForm.None, PatternTable = [".word"] };
        f.Manager.Load(f.Source("probe", rule), new Probe());
        var invalid = commandFirst ? f.Source("probe", rule, plain) : f.Source("probe", plain, rule);
        var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(invalid));
        Assert.Contains("Message/Prefix 参数 1", error.Message);
        Assert.Contains("Only", error.Message);
        await f.Dispatch(TestMessages.Group(".rkept"));
        Assert.Equal("kept", Assert.Single(f.Sender.Sent).Text);
    }

    [Fact]
    public void CommandParameterCannotLeakIntoOtherEntries() {
        using var f = new RoutingFixture();
        var rule = Command("Only");
        var bundle = f.Source("probe", rule);
        foreach (var type in new[] { EventType.MessageReceived, EventType.Start }) {
            var listener = new EventBinding(type, "probe", rule.DeclaringType, rule.Method, rule.Activator);
            Reject(bundle with { EventTable = [listener] }, type.ToString());
        }
        Reject(bundle with { InlineTable = [new("key", "probe", rule.DeclaringType, rule.Method, rule.Activator)] }, "Inline");
        Reject(bundle with { TimerTable = [new("probe", rule.DeclaringType, rule.Method, false, 10, null, 1, rule.Activator)] }, "Timer");

        void Reject(ModuleBundle source, string entry) {
            var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(source));
            Assert.Contains(entry + " 参数 1", error.Message);
            Assert.Contains("CommandInput", error.Message);
            Assert.Empty(f.Manager.LoadedSourceTable);
        }
    }

    [Theory]
    [InlineData("Nullable", 1)]
    [InlineData("Duplicate", 2)]
    [InlineData("ByRef", 1)]
    public void InvalidCommandParametersAreRejected(string method, int index) {
        using var f = new RoutingFixture();
        var error = Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("probe", Command(method))));
        Assert.Contains($"Command 参数 {index}", error.Message);
        Assert.Contains(method, error.Message);
    }

    [Fact]
    public void RejectInvalidCommandFormsAndSharedPrefixConflicts() {
        using var f = new RoutingFixture();
        var rule = Command();
        foreach (var invalid in new[] {
            rule with { PatternTable = ["."] }, rule with { PatternTable = ["。  "] },
            rule with { PatternTable = ["r"] }, rule with { CommandForm = (CommandForm)99 },
            rule with { CommandForm = CommandForm.Bare }, rule with { Type = MessageMatchType.Exact }
        })
            Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("probe", invalid)));
        var other = f.Rule(".R", MessageMatchType.Prefix, priority: 1);
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("probe", rule, other)));
    }
}
