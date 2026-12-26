using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class TemplateTests {
    [Fact]
    public void PositionalAliasesBindOnlyToExplicitlyRequiredFields() {
        var definition = new ReplyDefinition("test", new ReplyTextAttribute("{1} {0}", "first", "second"), new());
        Assert.Equal<string>(["first", "second"], definition.RequiredTable);
        Assert.Throws<InvalidOperationException>(() =>
            new ReplyDefinition("test", new ReplyTextAttribute("{1}", "only"), new()));
    }

    [Fact]
    public void NamedFieldsAreImmutableAndIgnoreCase() {
        var original = ReplyData.From(("player", "朗姆"));
        var extended = original.With("result", "成功");
        Assert.Equal("朗姆", extended.ValueTable["PLAYER"].Text);
        Assert.False(original.ValueTable.ContainsKey("result"));
        Assert.Throws<ArgumentException>(() => extended.With("Result", "重复"));
    }

    [Fact]
    public void LiteralAndTemplateValuesRemainDistinct() {
        var data = ReplyData.From("{unknown}").WithTemplate("next", "{unknown}");
        Assert.False(data.ValueTable["result"].IsTemplate);
        Assert.True(data.ValueTable["next"].IsTemplate);
    }

    [Fact]
    public async Task EscapedBracesAndLegacySplitTextStayLiteral() {
        using var fixture = new RoutingFixture();
        Assert.Equal("{roll}(split)", Assert.Single(await fixture.Renderer.ExpandAsync("{{roll}}(split)", default)));
        Assert.Empty(fixture.Diagnostics);
    }
}
