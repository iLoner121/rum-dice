using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class TemplateTests {
    private sealed class TemplateFixture : IDisposable {
        private readonly TemporaryDirectory _temp = new();

        public IMsgTool MsgTool { get; }

        public TemplateFixture() {
            try {
                var settings = new AppSetting();
                var env = RuntimeEnv.Create(_temp.Root, settings);
                var logger = InterfaceStub.Create<IRumLogger>((_, _) => null);
                var dataCenter = new DataCenter(logger, env);

                var words = new ReturnWordTable();
                words.table.Add("test.echo", new() { ["default"] = "你好 {0}!", ["named"] = "你好 {name}!" });
                Assert.True(dataCenter.TryCreateFile(settings.FileConfig.ReturnWordTable, words, out var status));
                Assert.Equal(CreateFileStatus.Created, status);

                var returnWordStore = new ReturnWordStore(dataCenter, env, logger);
                MsgTool = new MsgTool(returnWordStore, logger);
            }
            catch {
                Dispose();
                throw;
            }
        }

        public void Dispose() => _temp.Dispose();
    }

    [Fact]
    public void PositionalTemplateReplacesArgument() {
        using var fixture = new TemplateFixture();
        Assert.Equal("你好 世界!", fixture.MsgTool.GenerateMsg("test.echo", new List<string> { "世界" }));
    }

    [Fact]
    public void NamedTemplateSelectsRequestedVariant() {
        using var fixture = new TemplateFixture();
        Assert.Equal("你好 朗姆!", fixture.MsgTool.GenerateMsg("test.echo", new Dictionary<string, string> { ["name"] = "朗姆" }, "named"));
    }

    [Fact]
    public void LiteralArgumentIsPreserved() {
        using var fixture = new TemplateFixture();
        Assert.Equal("你好 {unknown}!", fixture.MsgTool.GenerateMsg("test.echo", new List<string> { "{unknown}" }));
    }

    [Fact]
    public void ReplyKeepsGroupPlatformAndDestination() {
        var post = new GroupMsg { MsgType = MsgType.Group, BotType = BotType.QQbot, GroupID = 42 };
        var send = MsgHelper.MakeSend("reply", post);
        Assert.IsType<OneBotSend>(send);
        Assert.Equal("reply", send.Msg);
        Assert.Equal(42L, send.GroupID);
        Assert.Equal(BotType.QQbot, send.BotType);
    }
}
