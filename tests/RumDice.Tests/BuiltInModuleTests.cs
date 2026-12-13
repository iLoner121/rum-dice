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
    private readonly RecordingPlatformClient _platform = new(BotType.QQbot);
    private readonly MessageSender _sender;
    private readonly IHost _host;
    private readonly EventManager _events;
    private readonly ReturnWordStore _replies;

    public BuiltInModuleTests() {
        string config = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        WriteResource("System/Text/ReturnWordTable.json", """
            {
              "fileType": "ReturnWordTable",
              "table": {
                "RumDice.Module.IDeckManager.DrawCard": { "default": "抽牌结果：{0}" },
                "RumDice.Module.IDeckManager.DeckList": { "default": "共{牌堆数量}个：\n{牌堆列表}" },
                "RumDice.Module.ICharacterManager.ShowCharacterList": { "default": "角色：\n{0}" },
                "RumDice.Module.ICharacterManager.CharacterChange": { "default": "切换完成" },
                "RumDice.Module.IExample.TestEcho": { "default": "回声：{0}" },
                "RumDice.Module.IExample.TestKeyWord2": { "default": "KW2：{0}" }
              }
            }
            """);
        WriteResource("System/Text/DefaultRes.json", """{"fileType":"ReturnWordTable","table":{}}""");
        WriteResource("Deck/AllDeck.json", """{"fileType":"Deck","table":{"塔罗":["愚者"],"a+b":["符号牌"]}}""");
        WriteResource("Character/CharacterList.json", """
            {"fileType":"CharacterList","table":{"小雨":{"name":"小雨","table":{"问候":"你好"}}}}
            """);

        _host = Startup.BuildHost(LaunchConfiguration.Load(config, run: false), _temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(_platform);
        });
        _sender = _host.Services.GetRequiredService<MessageSender>();
        _events = _host.Services.GetRequiredService<EventManager>();
        _replies = _host.Services.GetRequiredService<ReturnWordStore>();
    }

    private void WriteResource(string relativePath, string json) {
        string path = Path.Combine(_temp.Root, "File", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    public async Task InitializeAsync() {
        await _host.Services.GetRequiredService<DataCenter>().ScanAll();
        await _replies.LoadAsync([]);
        await _events.HandleEvent(AllType.Start, new Post());
    }

    public Task DisposeAsync() {
        _host.Dispose();
        _temp.Dispose();
        return Task.CompletedTask;
    }

    private async Task SendPrivateAsync(string text) {
        _events.HandlePrivateMessage(new PrivateMsg {
            MsgType = MsgType.Private, BotType = BotType.QQbot, UserID = 10001, Msg = text
        });
        await _sender.DrainOnceAsync(applyDelay: false);
    }

    private async Task SendGroupAsync(string text) {
        _events.HandleGroupMessage(new GroupMsg {
            MsgType = MsgType.Group, BotType = BotType.QQbot, GroupID = 20002, Msg = text
        });
        await _sender.DrainOnceAsync(applyDelay: false);
    }

    [Fact]
    public async Task DeckManagerListsDecksAndExpandsDrawTemplateBeforeSending() {
        await SendPrivateAsync("牌堆");
        Assert.Contains("塔罗", Assert.Single(_platform.Sent).Msg);
        _platform.Sent.Clear();
        await SendPrivateAsync(".draw 塔罗");
        Assert.Equal("抽牌结果：愚者", Assert.Single(_platform.Sent).Msg);
        _platform.Sent.Clear();
        await SendPrivateAsync(".draw a+b");
        Assert.Equal("抽牌结果：符号牌", Assert.Single(_platform.Sent).Msg);
    }

    [Fact]
    public async Task CharacterManagerOnlyListsAndSwitchesCharactersInGroups() {
        var original = _replies.ActiveReturnWordTable;
        await SendPrivateAsync(".CharacterList");
        await SendPrivateAsync("小雨.CharacterChange");
        Assert.Empty(_platform.Sent);
        Assert.Same(original, _replies.ActiveReturnWordTable);

        await SendGroupAsync(".CharacterList");
        Assert.Contains("1 小雨", Assert.Single(_platform.Sent).Msg);
        _platform.Sent.Clear();
        await SendGroupAsync("小雨.CharacterChange");
        Assert.Equal("切换完成", Assert.Single(_platform.Sent).Msg);
        Assert.Equal("你好", _replies.ActiveReturnWordTable!.table["问候"]["default"]);
    }

    [Fact]
    public async Task ExampleAppliesPriorityExpandsEchoAndHandlesGroupRecall() {
        await SendPrivateAsync(".prefixtest hello");
        Assert.Equal("KW2：TestKeyWord2的参数", Assert.Single(_platform.Sent).Msg);
        _platform.Sent.Clear();
        await SendPrivateAsync("echo {echotest}");
        Assert.Equal("回声：很高兴程序运行一切正常", Assert.Single(_platform.Sent).Msg);
        _platform.Sent.Clear();
        await SendPrivateAsync("replytest");
        Assert.Equal("KW2：TestKeyWord3的参数", Assert.Single(_platform.Sent).Msg);
        _platform.Sent.Clear();
        await _events.HandleEvent(AllType.GroupRecall, new GroupRecallNotice {
            BotType = BotType.QQbot, GroupID = 20002
        });
        await _sender.DrainOnceAsync(applyDelay: false);
        var reply = Assert.Single(_platform.Sent);
        Assert.Contains("撤回", reply.Msg);
        Assert.Equal(20002, reply.GroupID);
    }
}
