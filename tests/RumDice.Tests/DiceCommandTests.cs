using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using RumDice.Module;
using Xunit;

namespace RumDice.Tests;

public sealed class DiceCommandTests : IDisposable {
    private readonly TemporaryDirectory _temp = new();
    private readonly RecordingPlatformClient _qq = new(Platform.QQ);

    private IHost Start(RecordingPlatformClient? kook = null) {
        string config = Path.Combine(_temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        return Startup.BuildHost(LaunchConfiguration.Load(config, false), _temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(_qq);
            if (kook != null) services.AddSingleton<IPlatformClient>(kook);
        });
    }

    private static async Task Send(IHost host, Message message) {
        await host.Services.GetRequiredService<PostReceiver>().DispatchAsync(message);
        await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
    }

    [Theory]
    [InlineData("echoX", null)]
    [InlineData(".echoX", "X")]
    [InlineData("echo   echo Hi  ", "echo Hi  ")]
    [InlineData("echo\t你好", "\t你好")]
    [InlineData("echo A  B\n{player} ", "A  B\n{player} ")]
    [InlineData("roll 2d6", null)]
    [InlineData(".reply", null)]
    [InlineData(".random", null)]
    [InlineData(".helpful", null)]
    public async Task CommandBoundariesAndLiteralTail(string input, string? expected) {
        using var host = Start();
        await Send(host, TestMessages.Direct(input));
        if (expected is null) Assert.Empty(_qq.Sent);
        else Assert.Equal(expected, Assert.Single(_qq.Sent).Text);
    }

    [Fact]
    public async Task PublicCommandsUseSourceChatAndLiteralText() {
        using var host = Start();
        foreach (string ignored in new[] { "r 1d6", "你好", ".reply", ".random", ".botany", ".helpful" })
            await Send(host, TestMessages.Direct(ignored));
        Assert.Empty(_qq.Sent);
        var message = TestMessages.Group("  。RoLL2d1+2 {split}{player}");
        await Send(host, message);
        var reply = Assert.Single(_qq.Sent);
        Assert.Equal("【{split}{player}】2d1+2 = [1+1]+2 = 4", reply.Text);
        Assert.Equal(message.Target, reply.Target);
        Assert.Equal(message.Link, reply.Link);
        foreach (var (input, expected) in new[] {
            (".r", "1d100 = ["), (".rd1", "d1 = [1] = 1"), (".rh d1", "d1 = [1] = 1"),
            (".ra侦查60", "侦查检定"), (".rb 60", "奖励骰"), (".rp 60", "惩罚骰"),
            (".sc 50 0/1d6", "未保存"), (".sc　60\t 0/1d6", "未保存"),
            (".sc 60 0/1 extra", "用法"), (".sc 2147483648 0/1", "用法"),
            (".help" + new string(' ', 128) + "r", "指令名过长"),
            (".r 1d1 + 2 理由", "【理由】"), (".ra", "技能值"), (".sc 60", "用法"),
            (".r d0", "每枚"), (".r 1/0", "除数"), (".r 2147483647+1", "整数范围"),
            (".bot", "在线"), (".bot help", ".rh"), (".bot status", "在线"), (".bot off", "仅支持"),
            (".help", ".r 3d6+2"), ("。帮助 。RH", "私信"), (".help 未知", "没有找到")
        }) {
            _qq.Sent.Clear();
            await Send(host, TestMessages.Direct(input));
            Assert.Contains(expected, Assert.Single(_qq.Sent).Text);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HiddenRollNeverFallsBackToPublicChat(bool failPrivate) {
        var kook = new RecordingPlatformClient(Platform.Kook) {
            BeforeSend = reply => failPrivate && reply.Target!.EndpointType == "user"
                ? ValueTask.FromException(new InvalidOperationException("拒收私信")) : ValueTask.CompletedTask
        };
        using var host = Start(kook);
        await Send(host, TestMessages.Group(".rh 3d1 秘密"));
        Assert.Equal("当前会话不支持转私信暗骰，请私聊我使用 .rh。", Assert.Single(_qq.Sent).Text);
        var dm = new Target(Platform.Kook, "kook", "user", "5");
        var source = new Message(new Connection("kook", Platform.Kook, "99"), DateTimeOffset.UtcNow, "3",
            new Sender("5", "name"), ScopeChain.Single(new Scope(ScopeType.Channel, "2")),
            ".rh 3d1 秘密", "channel", "2") { SenderDirectTarget = dm };
        await Send(host, source);
        var notice = Assert.Single(kook.Sent, reply => reply.Target == source.Target);
        Assert.Equal("暗骰只通过私信发送，请检查私信权限。", notice.Text);
        Assert.Equal(failPrivate ? 1 : 2, kook.Sent.Count);
        if (!failPrivate) {
            var hidden = Assert.Single(kook.Sent, reply => reply.Target == dm);
            Assert.Contains("【秘密】3d1 = [1+1+1] = 3", hidden.Text);
            Assert.Null(hidden.Link);
        }
    }

    [Fact]
    public void EveryRegisteredPlayerCommandHasHelp() {
        var methods = typeof(BotCommands).Assembly.GetExportedTypes()
            .Where(type => type.IsDefined(typeof(RumModuleAttribute)))
            .SelectMany(type => type.GetMethods());
        foreach (string name in methods.SelectMany(m => m.GetCustomAttributes<CommandMatchAttribute>())
                     .SelectMany(c => c.PatternTable))
            Assert.DoesNotContain("没有找到", BotCommands.Describe(name));
    }

    public void Dispose() => _temp.Dispose();
}
