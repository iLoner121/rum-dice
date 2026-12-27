using System.Security.Cryptography;
using RumDice.Framework;

namespace RumDice.Module;

[RumModule]
public sealed class DiceCommands {
    [CommandMatch("r", "roll", "rh", "ra", "rb", "rp", "sc")]
    public List<Reply> Execute(Message message, Context context) {
        var match = context.Match!;
        string command = match.MatchedText[1..].ToLowerInvariant();
        var tail = message.Text.AsSpan(match.ArgumentStart!.Value);
        // .r 接受紧跟的 d20 或数字，但不应把 .reply 等其他英文单词当成掷骰。
        if (!tail.IsEmpty && char.IsAsciiLetter(tail[0]) &&
            !(command is "r" or "roll" or "rh" && tail[0] is 'd' or 'D'))
            return [];
        bool hidden = command == "rh" && message.ScopeChain.Current.Type != ScopeType.Direct;
        if (hidden && message.SenderDirectTarget == null)
            return [new Reply("当前会话不支持转私信暗骰，请私聊我使用 .rh。")];

        try {
            var args = tail.Trim();
            if (args.Length > DiceExpression.MaxLength) throw new FormatException($"参数最多 {DiceExpression.MaxLength} 字符");
            string input = args.ToString();
            string result = command switch {
                "ra" => PercentileCheck.Check(input, 0, Roll),
                "rb" => PercentileCheck.Check(input, 1, Roll),
                "rp" => PercentileCheck.Check(input, -1, Roll),
                "sc" => PercentileCheck.Sanity(input, Roll),
                _ => DiceExpression.Evaluate(input, Roll)
            };
            if (!hidden) return [new Reply(result)];
            return [
                new Reply($"暗骰结果　{result}") { Target = message.SenderDirectTarget },
                new Reply("暗骰只通过私信发送，请检查私信权限。")
            ];
        } catch (FormatException error) {
            return [new Reply($"{error.Message}。查看 .help {command}")];
        } catch (OverflowException) {
            return [new Reply("数值超出整数范围，请缩小算式。")];
        } catch (DivideByZeroException) {
            return [new Reply("除数不能为零。")];
        }
    }

    private static int Roll(int sides) => RandomNumberGenerator.GetInt32(1, sides + 1);
}
