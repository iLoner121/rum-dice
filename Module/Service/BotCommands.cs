using System.Reflection;
using RumDice.Framework;

namespace RumDice.Module;

[RumModule]
public sealed class BotCommands {
    // 总览和单项帮助共用这份目录。用法首词也是查询键。
    private static readonly (string Usage, string Summary, string Details)[] Commands = [
        (".r 3d6+2", "公开掷骰", "省略参数掷 1d100。支持 .rd20、.roll、括号和 + - * /，除法向零取整。空格后可写原因，如 .r 1d20+3 侦查。每次最多 100 枚，每枚最多 10000 面。"),
        (".rh d100", "暗骰", "用法同 .r。KOOK 频道结果只发到本人私信。QQ 群请改用私聊。"),
        (".ra 侦查 60", "技能检定", "技能值 0–100，名称可省略。1 大成功，100 或技能低于 50 时的 96–99 大失败。其余按五分之一、二分之一和全值判定。"),
        (".rb 60", "奖励骰", "同 .ra，增加一枚十位骰，取较小结果。"),
        (".rp 60", "惩罚骰", "同 .ra，增加一枚十位骰，取较大结果。"),
        (".sc 60 0/1d6", "理智检定", "依次填写当前理智和成功损失/失败损失。损失可填 0–100 或一组骰子。大失败取最大损失，不保存结果。"),
        (".draw 牌堆名", "抽牌", "发送 牌堆 查看已加载的牌堆，再用 .draw 加牌堆名抽牌。"),
        ("echo 你好", "文本回显", "可用 echo 或 .echo，后接要回显的文字。"),
        (".bot", "查看状态", "输入 .bot 或 .bot status 查看版本和响应状态，.bot help 查看指令。"),
        (".help r", "查看用法", "发送 .help 查看全部指令，.help 加指令名查看说明。支持英文句点和中文句号。")
    ];

    [CommandMatch("help", "帮助", RequireSeparator = true)]
    public string Help(Message message, Context context) =>
        Describe(message.Text[context.Match!.ArgumentStart!.Value..]);

    internal static string Describe(string input) {
        if (input.Length > 128) return "指令名过长，请发送 .help 查看列表。";
        string name = input.Trim().TrimStart('.', '。').ToLowerInvariant();
        if (name == "") return "RumDice 指令\n" + string.Join('\n',
            Commands.Select(c => $"{c.Usage}　{c.Summary}"));
        name = name switch { "roll" => "r", "帮助" => "help", _ => name };
        foreach (var command in Commands)
            if (command.Usage.Split(' ')[0].TrimStart('.') == name)
                return $"{command.Summary}　{command.Usage}\n{command.Details}";
        return "没有找到这条指令，请发送 .help 查看列表。";
    }

    [CommandMatch("bot", RequireSeparator = true)]
    public string Status(Message message, Context context) {
        string args = message.Text[context.Match!.ArgumentStart!.Value..].Trim();
        if (args.Equals("help", StringComparison.OrdinalIgnoreCase)) return Describe("");
        if (args.Length > 0 && !args.Equals("status", StringComparison.OrdinalIgnoreCase))
            return "当前仅支持 .bot 查看状态，发送 .help 查看指令。";
        var version = typeof(BotCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0];
        return $"RumDice {version} 在线，发送 .help 查看指令。";
    }
}
