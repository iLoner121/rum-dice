using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class BuiltInModuleTests : IAsyncLifetime {
    private readonly TemporaryDirectory _temp = new();
    private readonly RecordingPlatformClient _platform = new(Platform.QQ);
    private readonly MessageSender _sender;
    private readonly IHost _host;
    private readonly EventManager _events;

    public BuiltInModuleTests() {
        string config = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        WriteResource("System/Text/ReplyTable.json", """
            {
              "fileType":"ReplyTable",
              "table":{
                "Example.TestEcho":"回声：{text}",
                "Example.TestKeyWord2":"KW2：{result}",
                "DeckManager.DeckList":"共{count}个：{decks}",
                "DeckManager.DrawCard":"{deck}：{result}"
              }
            }
            """);
        WriteResource("Deck/AllDeck.json", """
            {"fileType":"Deck","table":{"塔罗":["愚者"],"a+b":["符号牌"],"_隐藏":["秘密"],"_合并":["(0%)旧"],"_保留":["原有"]}}
            """);
        WriteResource("Deck/Extra.json", """
            {
              "fileType":"Deck",
              "table":{"牌面":["(0%)空","(1%){draw:塔罗}{split}"],"空":[],"非法":["(-1%)无效"],"_合并":["新"],"_保留":["(0%)忽略"],"套牌":["(0%)空"]},
              "templates":{"套牌":["抽到{draw:隐藏}和{draw:合并}"],"_循环":["{draw:循环}"]}
            }
            """);
        WriteResource("Character/CharacterList.json", """
            {"fileType":"CharacterList","table":{"旧角色":{"name":"旧角色","table":{"Example.TestEcho":"old"}}}}
            """);

        _host = Startup.BuildHost(LaunchConfiguration.Load(config, run: false), _temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(_platform);
        });
        _sender = _host.Services.GetRequiredService<MessageSender>();
        _events = _host.Services.GetRequiredService<EventManager>();
    }

    private void WriteResource(string relativePath, string json) {
        string path = Path.Combine(_temp.Root, "File", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    public async Task InitializeAsync() {
        await _host.Services.GetRequiredService<DataCenter>().ScanAll();
        _host.Services.GetRequiredService<ReplyTextStore>().Load();
        await _events.HandleEvent(EventType.Start);
    }

    public Task DisposeAsync() {
        _host.Dispose();
        _temp.Dispose();
        return Task.CompletedTask;
    }

    private async Task SendPrivateAsync(string text) {
        await _host.Services.GetRequiredService<PostReceiver>().DispatchAsync(TestMessages.Direct(text));
        await _sender.DrainOnceAsync(applyDelay: false);
    }

    private async Task SendGroupAsync(string text) {
        await _host.Services.GetRequiredService<PostReceiver>().DispatchAsync(TestMessages.Group(text));
        await _sender.DrainOnceAsync(applyDelay: false);
    }

    [Fact]
    public async Task DeckManagerListsDecksAndDrawsOnceBeforeSending() {
        await SendPrivateAsync("牌堆");
        Assert.Equal("共4个：塔罗\na+b\n牌面\n套牌", Assert.Single(_platform.Sent).Text);
        _platform.Sent.Clear();
        await SendPrivateAsync(".draw 塔罗");
        Assert.Equal("塔罗：愚者", Assert.Single(_platform.Sent).Text);
        _platform.Sent.Clear();
        await SendPrivateAsync("  。DrAw  %a+b  ");
        Assert.Equal("a+b：符号牌", Assert.Single(_platform.Sent).Text);
    }

    [Fact]
    public async Task RemovedCharacterCommandsCannotChangeReplies() {
        await SendPrivateAsync(".CharacterList");
        await SendPrivateAsync("旧角色.CharacterChange");
        await SendGroupAsync(".CharacterList");
        await SendGroupAsync("旧角色.CharacterChange");
        Assert.Empty(_platform.Sent);
        await SendGroupAsync("echo hi");
        Assert.Equal("回声：hi", Assert.Single(_platform.Sent).Text);
    }

    [Fact]
    public async Task ExplicitDeckTemplatesExpandInCommandsAndInlineWithCycleProtection() {
        await SendGroupAsync(".draw 套牌");
        Assert.Equal("套牌：抽到秘密和新", Assert.Single(_platform.Sent).Text);
        var renderer = _host.Services.GetRequiredService<ReplyRenderer>();
        Assert.Equal("原有", Assert.Single(await renderer.ExpandAsync("{draw:保留}", default)));
        Assert.Equal("抽到秘密和新", Assert.Single(await renderer.ExpandAsync("{draw:套牌}", default)));
        Assert.Equal("{draw:循环}", Assert.Single(await renderer.ExpandAsync("{draw:循环}", default)));
    }

    [Fact]
    public async Task DrawnRawTextIsNeverReevaluatedAndInvalidDecksAreSkipped() {
        await SendGroupAsync("draw 牌面");
        await SendGroupAsync(".draw 空");
        await SendGroupAsync(".draw 非法");
        Assert.Equal(["牌面：{draw:塔罗}{split}", "没有这个名字的牌堆哦", "没有这个名字的牌堆哦"],
            _platform.Sent.Select(r => r.Text));
        var renderer = _host.Services.GetRequiredService<ReplyRenderer>();
        Assert.Equal("秘密", Assert.Single(await renderer.ExpandAsync("{DRAW:隐藏}", default)));
        Assert.Equal("{draw:塔罗}{split}", Assert.Single(await renderer.ExpandAsync("{draw:牌面}", default)));
        Assert.Equal("{draw:不存在}", Assert.Single(await renderer.ExpandAsync("{draw:不存在}", default)));
    }

    [Fact]
    public async Task ExampleAppliesPriorityPreservesEchoAndReturnsBatches() {
        await SendPrivateAsync(".prefixtest hello");
        Assert.Equal("KW2：TestKeyWord2的参数", Assert.Single(_platform.Sent).Text);
        _platform.Sent.Clear();
        await SendPrivateAsync("echo {echotest}");
        Assert.Equal("回声：{echotest}", Assert.Single(_platform.Sent).Text);
        _platform.Sent.Clear();
        await SendPrivateAsync("replytest");
        Assert.Equal("TestKeyWord3的参数", Assert.Single(_platform.Sent).Text);
        Assert.Equal(TestMessages.Direct().Target, Assert.Single(_platform.Sent).Target);
    }
}
