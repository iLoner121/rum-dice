using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class TemplateTests {
    private sealed class TemplateFixture : IDisposable {
        private readonly StaticScope _statics = new();
        private readonly TemporaryDirectory _temp = new();

        public TemplateFixture() {
            try {
                var settings = new AppSetting();
                var logger = InterfaceStub.Create<IRumLogger>((_, _) => null);
                _statics.Capture<DataCenter>();
                var dataCenter = new DataCenter(logger);
                dataCenter.Initialize(settings, _temp.Root);

                var words = new ReturnWordTable();
                words.table.Add("test.echo", new() { ["default"] = "你好 {0}!", ["named"] = "你好 {name}!" });
                Assert.True(dataCenter.TryCreateFile(settings.FileConfig.ReturnWordTable, words, out var status));
                Assert.Equal(CreateFileStatus.Created, status);

                _statics.Set<CoreData>(InterfaceStub.Create<ICoreData>((m, _) => m.Name == "get_Setting"
                    ? settings : throw new InvalidOperationException(m.Name)));
                _statics.Set<RumLogger>(logger);
            }
            catch {
                Dispose();
                throw;
            }
        }

        public void Dispose() {
            _statics.Dispose();
            _temp.Dispose();
        }
    }

    [Fact] public void PositionalTemplateReplacesArgument() {
        using var scope = new TemplateFixture();
        Assert.Equal("你好 世界!", new MsgTool().GenerateMsg("test.echo", new List<string> { "世界" }));
    }
    [Fact] public void NamedTemplateSelectsRequestedVariant() {
        using var scope = new TemplateFixture();
        Assert.Equal("你好 朗姆!", new MsgTool().GenerateMsg("test.echo", new Dictionary<string, string> { ["name"] = "朗姆" }, "named"));
    }
    [Fact] public void LiteralArgumentIsPreserved() {
        using var scope = new TemplateFixture();
        Assert.Equal("你好 {unknown}!", new MsgTool().GenerateMsg("test.echo", new List<string> { "{unknown}" }));
    }
    [Fact] public void ReplyKeepsGroupPlatformAndDestination() {
        var post = new GroupMsg { MsgType = MsgType.Group, BotType = BotType.QQbot, GroupID = 42 };
        var send = new MsgTool().MakeSend("reply", post);
        Assert.IsType<OneBotSend>(send); Assert.Equal("reply", send.Msg);
        Assert.Equal(42L, send.GroupID); Assert.Equal(BotType.QQbot, send.BotType);
    }
}
