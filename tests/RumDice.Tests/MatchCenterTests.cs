using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class MatchCenterTests {
    [Fact]
    public void PriorityThenExactPrefixAndComplexWithScopeFallback() {
        using var f = new RoutingFixture();
        var low = f.Rule("Roll", priority: int.MaxValue);
        f.Manager.Load(f.Source("low", low));
        var exact = f.Rule("Roll", scope: ChatScope.Private);
        var prefix = f.Rule("R", MessageMatchType.Prefix, sensitive: true);
        var longer = f.Rule("rol", MessageMatchType.Prefix, scope: ChatScope.Private);
        var contains = f.Rule("o", MessageMatchType.Contains);
        f.Manager.Load(f.Source("default", contains, prefix, longer, exact));
        Assert.True(f.Match.TryMatchMessage("Roll", out var result));
        Assert.Equal(MessageMatchType.Exact, result.Rule.Type);
        Assert.True(f.Match.TryMatchMessage("Roll", out result, r => r.Type != MessageMatchType.Exact));
        Assert.Equal("Rol", result.MatchedText);
        Assert.True(f.Match.TryMatchMessage("Roll", out result, r => r.Scope != ChatScope.Private));
        Assert.Equal("R", result.MatchedText);
        Assert.True(f.Match.TryMatchMessage("roll", out result, r => r.Scope != ChatScope.Private));
        Assert.Equal("o", result.MatchedText);
        Assert.True(f.Match.TryMatchMessage("Roll", out result, r => r.SourceId != "default"));
        Assert.Equal(int.MaxValue, result.Rule.Priority);
        f.Manager.Load(f.Source("high", f.Rule("Roll", priority: int.MinValue)));
        Assert.True(f.Match.TryMatchMessage("roll", out result));
        Assert.Equal(int.MinValue, result.Rule.Priority);
        Assert.False(f.Match.TryMatchMessage("Roll", out _, _ => false));
    }

    [Theory]
    [InlineData(MessageMatchType.Contains, "xfox fox\t", true)]
    [InlineData(MessageMatchType.Contains, "xfoxes", false)]
    [InlineData(MessageMatchType.Contains, "a\tRED CAT\nend", true)]
    [InlineData(MessageMatchType.Contains, "red", false)]
    [InlineData(MessageMatchType.ContainsAll, "Fox\nred cat", true)]
    [InlineData(MessageMatchType.ContainsAll, "red cat foxes", false)]
    [InlineData(MessageMatchType.ContainsAll, "fox", false)]
    [InlineData(MessageMatchType.Prefix, "FOX\u3000x", true)]
    [InlineData(MessageMatchType.Prefix, "fox.", false)]
    [InlineData(MessageMatchType.Prefix, "red cat!", false)]
    [InlineData(MessageMatchType.Prefix, "red cat", true)]
    [InlineData(MessageMatchType.Suffix, "a\tfox", true)]
    [InlineData(MessageMatchType.Suffix, "a\nred cat", true)]
    [InlineData(MessageMatchType.Suffix, "firefox", false)]
    public void WholeWordRecognizesWhitespaceWithoutSplittingPhrases(MessageMatchType mode, string input, bool expected) {
        using var f = new RoutingFixture();
        var rule = f.Rule("fox", mode, wholeWord: true) with { PatternTable = ["fox", "red cat"] };
        f.Manager.Load(f.Source("words", rule));
        Assert.Equal(expected, f.Match.TryMatchMessage(input, out _));
    }

    [Theory]
    [InlineData(MessageMatchType.Exact, "  FoX  ", "FoX")]
    [InlineData(MessageMatchType.Prefix, "FOX jumps", "FOX")]
    [InlineData(MessageMatchType.Suffix, "a FoX", "FoX")]
    [InlineData(MessageMatchType.Contains, "xfox FOx fOx", "FOx")]
    [InlineData(MessageMatchType.ContainsAll, "  Red  FOX  ", "Red  FOX")]
    [InlineData(MessageMatchType.Regex, "first Fox42 FOX99", "Fox42")]
    public void MatchedTextPreservesTheOriginalSlice(MessageMatchType matchType, string input, string expected) {
        using var f = new RoutingFixture();
        var rule = f.Rule("fox", matchType, wholeWord: true);
        if (matchType == MessageMatchType.ContainsAll)
            rule = rule with { PatternTable = ["fox", "red"] };
        if (matchType == MessageMatchType.Regex)
            rule = rule with { PatternTable = ["fox[0-9]+"] };
        f.Manager.Load(f.Source("original", rule));
        Assert.True(f.Match.TryMatchMessage(input, out var result));
        Assert.Equal(expected, result.MatchedText);
    }

    [Fact]
    public void FilteredHighPriorityRegexDoesNotTimeOutInAnotherScope() {
        using var f = new RoutingFixture();
        var slow = f.Rule("^(a+)+$", MessageMatchType.Regex, priority: 1, scope: ChatScope.Private) with {
            TimeoutMs = 1
        };
        f.Manager.Load(f.Source("filtered", slow, f.Rule("!", MessageMatchType.Suffix)));
        string input = new string('a', 10000) + "!";
        Assert.True(f.Match.TryMatchMessage(input, out var result, r => (r.Scope & ChatScope.Group) != 0));
        Assert.Equal("!", result.MatchedText);
        Assert.Empty(f.Diagnostics);

        Assert.True(f.Match.TryMatchMessage(input, out _, r => (r.Scope & ChatScope.Private) != 0));
        Assert.Equal(["Warn"], f.Diagnostics);
    }

    [Fact]
    public void RegexOperatesOnTrimmedOriginalAndDoesNotShortCircuitOtherRules() {
        using var f = new RoutingFixture();
        var insensitive = f.Rule("^miss$", MessageMatchType.Regex);
        var sensitive = f.Rule("^ABC[0-9]+$", MessageMatchType.Regex, sensitive: true);
        var literal = f.Rule("ABC", MessageMatchType.Contains, sensitive: true);
        f.Manager.Load(f.Source("patterns", insensitive, sensitive, literal));
        Assert.True(f.Match.TryMatchMessage(" MiSs  ", out _));
        Assert.True(f.Match.TryMatchMessage(" ABC42 ", out var match));
        Assert.Equal(MessageMatchType.Regex, match.Rule.Type);
        Assert.False(f.Match.TryMatchMessage("abc42", out _));
        Assert.True(f.Match.TryMatchMessage("xABC", out match));
        Assert.Equal(MessageMatchType.Contains, match.Rule.Type);
        Assert.False(f.Match.TryMatchMessage("no", out _));
    }

    [Fact]
    public void WarmRegexMissDoesNotAllocate() {
        using var f = new RoutingFixture();
        var regex = new ComplexRule(f.Rule("fox[0-9]+", MessageMatchType.Regex));
        const string input = "a fox without a number";
        Assert.Null(regex.Match(input));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            regex.Match(input);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void RegexTimeoutWarnsAndFallsThrough() {
        using var f = new RoutingFixture();
        var slow = f.Rule("^(a+)+$", MessageMatchType.Regex) with { TimeoutMs = 1 };
        f.Manager.Load(f.Source("patterns", slow, f.Rule("!", MessageMatchType.Suffix)));
        Assert.True(f.Match.TryMatchMessage(new string('a', 10000) + "!", out var result));
        Assert.Equal("!", result.MatchedText);
        Assert.Equal(["Warn"], f.Diagnostics);
    }

    [Theory]
    [InlineData(MessageMatchType.Exact)]
    [InlineData(MessageMatchType.Prefix)]
    public void ConflictsAreStrictEvenAcrossDisjointScopesAndOnOneMethod(MessageMatchType matchType) {
        using var f = new RoutingFixture();
        var upper = f.Rule("ABC", matchType, sensitive: true, scope: ChatScope.Group);
        var lower = f.Rule("abc", matchType, sensitive: true, scope: ChatScope.Private);
        f.Manager.Load(f.Source("both", upper, lower));
        Assert.True(f.Match.TryMatchMessage("ABC", out var result));
        Assert.Equal(ChatScope.Group, result.Rule.Scope);
        Assert.True(f.Match.TryMatchMessage("abc", out result));
        Assert.Equal(ChatScope.Private, result.Rule.Scope);
        Assert.False(f.Match.TryMatchMessage("Abc", out _));
        var folded = lower with { CaseSensitive = false };
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("other", folded)));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("both", folded, upper)));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("both", upper, upper)));
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(
            f.Source("both", upper with { PatternTable = ["A", "A"] })));
        Assert.Equal(["both"], f.Manager.LoadedSourceTable);
    }

    [Fact]
    public void PrefixExpansionConflictsWithRawKeywordAndBoundaryFailureFallsBack() {
        using var f = new RoutingFixture();
        f.Manager.Load(f.Bundle);
        var raw = f.Rule("。R", MessageMatchType.Prefix, int.MinValue);
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(f.Source("conflict", raw)));
        f.Manager.Load(f.Source("other", f.Rule(".c", MessageMatchType.Prefix, 7)));
        Assert.True(f.Match.TryMatchMessage(".check123", out var result));
        Assert.Equal(".c", result.MatchedText);
    }
}
