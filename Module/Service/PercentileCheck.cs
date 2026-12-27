using System.Globalization;
using System.Text.RegularExpressions;

namespace RumDice.Module;

internal static class PercentileCheck {
    private static readonly Regex Skill = new(@"^([^\d+＋−－-]*?)\s*([0-9]{1,3})(?:\s+([^\d]+))?\z", RegexOptions.NonBacktracking);
    private static readonly Regex Loss = new(@"^([0-9]{0,5})[dD]([0-9]{1,5})\z", RegexOptions.NonBacktracking);

    private static bool Fumble(int roll, int skill) => roll == 100 || (roll >= 96 && skill < 50);

    internal static string Grade(int roll, int skill) => roll switch {
        1 => "大成功",
        _ when Fumble(roll, skill) => "大失败",
        _ when roll <= skill / 5 => "极难成功",
        _ when roll <= skill / 2 => "困难成功",
        _ when roll <= skill => "成功",
        _ => "失败"
    };

    internal static string Check(string input, int bonus, Func<int, int> roll) {
        var match = Skill.Match(input);
        if (!match.Success || !TryScore(match.Groups[2].Value, out int score) ||
            (match.Groups[1].Length > 0 && match.Groups[3].Length > 0))
            throw new FormatException("请给出 0–100 的技能值，例如 .ra 侦查 60");
        string name = (match.Groups[1].Value + match.Groups[3].Value).Trim();
        int result = roll(100);
        string detail = "1d100";
        if (bonus != 0) {
            // 只重掷十位，共用个位。00 按 100 比较。
            int other = (roll(10) - 1) * 10 + result % 10;
            if (other == 0) other = 100;
            detail = $"{(bonus > 0 ? "奖励骰" : "惩罚骰")}[{result}, {other}]";
            result = bonus > 0 ? Math.Min(result, other) : Math.Max(result, other);
        }
        return $"{name}检定 {detail} = {result}/{score}，{Grade(result, score)}";
    }

    internal static string Sanity(string input, Func<int, int> roll) {
        string[] args = input.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        if (args.Length != 2 || !args[0].All(char.IsAsciiDigit) || !TryScore(args[0], out int sanity) ||
            args[1].Split('/') is not [var pass, var fail])
            throw new FormatException("用法 .sc 当前理智 成功损失/失败损失，例如 .sc 60 0/1d6");
        var success = ParseLoss(pass);
        var failure = ParseLoss(fail);
        int result = roll(100);
        bool fumble = Fumble(result, sanity);
        bool passed = result == 1 || (result <= sanity && !fumble);
        var (count, sides) = passed ? success : failure;
        int loss = 0;
        for (int i = 0; i < count; i++)
            loss += fumble || sides == 1 ? sides : roll(sides);
        return $"理智检定 1d100 = {result}/{sanity}，{Grade(result, sanity)}。损失 {loss}，剩余 {Math.Max(0, sanity - loss)}（未保存）";
    }

    private static bool TryScore(string text, out int score) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out score) && score is >= 0 and <= 100;

    private static (int Count, int Sides) ParseLoss(string text) {
        if (TryScore(text, out int flat)) return (flat, 1);
        var match = Loss.Match(text);
        if (match.Success) {
            int count = match.Groups[1].Length == 0 ? 1 : int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int sides = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (count is >= 1 and <= DiceExpression.MaxDice && sides is >= 1 and <= DiceExpression.MaxSides)
                return (count, sides);
        }
        throw new FormatException("损失应为 0–100 或一组骰子，例如 1d6");
    }
}
