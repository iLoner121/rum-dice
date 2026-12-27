using RumDice.Module;
using Xunit;

namespace RumDice.Tests;

public sealed class DiceExpressionTests {
    [Theory]
    [InlineData("", "1d100 = [100] = 100")]
    [InlineData("D20", "D20 = [20] = 20")]
    [InlineData("2d", "2d = [100+100] = 200")]
    [InlineData("3d6+2", "3d6+2 = [6+6+6]+2 = 20")]
    [InlineData("2 + 2D4 * 3", "2 + 2D4 * 3 = 2+[4+4]*3 = 26")]
    [InlineData("-( 2 d 6 + 1 ) / 2", "-( 2 d 6 + 1 ) / 2 = -([6+6]+1)/2 = -6")]
    [InlineData("d6 + d8 伤害", "【伤害】d6 + d8 = [6]+[8] = 14")]
    [InlineData("3-2-1", "3-2-1 = 0")]
    public void ArithmeticAndDetail(string input, string expected) =>
        Assert.Equal(expected, DiceExpression.Evaluate(input, sides => sides));

    [Theory]
    [InlineData("d0")]
    [InlineData("0d6")]
    [InlineData("1d10001")]
    [InlineData("101d1")]
    [InlineData("50d1+51d2")]
    [InlineData("(((((((((((((1)))))))))))))")]
    [InlineData("1d6+")]
    [InlineData("1d6foo")]
    [InlineData("d6 1d6")]
    [InlineData("1d6.5")]
    [InlineData("1)")]
    [InlineData("((1)")]
    [InlineData("System.Random()")]
    public void MalformedOrOverBudget(string input) =>
        Assert.Throws<FormatException>(() => DiceExpression.Evaluate(input, _ => 1));

    [Fact]
    public void LimitsApplyToEveryRollAndTheWholeInput() {
        int calls = 0;
        Assert.EndsWith(" = 1000000", DiceExpression.Evaluate("100d10000", sides => {
            calls++;
            return sides;
        }));
        Assert.Equal(100, calls);
        Assert.Throws<FormatException>(() => DiceExpression.Evaluate(new string('1', 129), _ => 1));
        Assert.Throws<OverflowException>(() => DiceExpression.Evaluate("2147483647+1", _ => 1));
        Assert.Throws<DivideByZeroException>(() => DiceExpression.Evaluate("10/(2-2)", _ => 1));
    }

    [Theory]
    [InlineData(1, 0, "大成功")]
    [InlineData(10, 50, "极难成功")]
    [InlineData(11, 50, "困难成功")]
    [InlineData(25, 51, "困难成功")]
    [InlineData(26, 51, "成功")]
    [InlineData(51, 51, "成功")]
    [InlineData(52, 51, "失败")]
    [InlineData(95, 49, "失败")]
    [InlineData(96, 49, "大失败")]
    [InlineData(96, 50, "失败")]
    [InlineData(100, 100, "大失败")]
    public void Thresholds(int roll, int skill, string grade) =>
        Assert.Equal(grade, PercentileCheck.Grade(roll, skill));

    [Theory]
    [InlineData("-1")]
    [InlineData("侦查 -20")]
    [InlineData("侦查−20")]
    [InlineData("侦查 －5")]
    [InlineData("101")]
    [InlineData("50 60")]
    public void InvalidScoresAreRejectedBeforeRolling(string input) {
        foreach (int bonus in new[] { -1, 0, 1 })
            Assert.Throws<FormatException>(() => PercentileCheck.Check(input, bonus, _ => throw new Exception()));
    }

    [Fact]
    public void ExtraTensDiePreservesUnitsAndTreatsZeroAsOneHundred() {
        Assert.Equal("侦查检定 奖励骰[100, 20] = 20/60，困难成功",
            PercentileCheck.Check("侦查60", 1, sides => sides == 100 ? 100 : 3));
        Assert.Equal("侦查检定 惩罚骰[20, 100] = 100/60，大失败",
            PercentileCheck.Check("60 侦查", -1, sides => sides == 100 ? 20 : 1));
        Assert.Contains("[67, 7] = 7/50", PercentileCheck.Check("50", 1, sides => sides == 100 ? 67 : 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("60")]
    [InlineData("60 0/1 extra")]
    [InlineData("-1 0/1")]
    [InlineData("+1 0/1")]
    [InlineData("６０ 0/1")]
    [InlineData("60\0 0/1")]
    [InlineData("101 0/1")]
    [InlineData("2147483648 0/1")]
    [InlineData("60 0/1/2")]
    public void InvalidSanityArgumentsFailBeforeRolling(string input) {
        Assert.Throws<FormatException>(() => PercentileCheck.Sanity(input, _ => throw new Exception()));
    }

    [Fact]
    public void SanityRollOnlySamplesSelectedLossAndNeverPersists() {
        Assert.Contains("损失 0，剩余 60", PercentileCheck.Sanity("　0060\t 0/1d6\n", _ => 40));
        Assert.Contains("损失 4，剩余 56", PercentileCheck.Sanity("60 0/2d6", sides => sides == 100 ? 78 : 2));
        Assert.Contains("损失 12，剩余 0", PercentileCheck.Sanity("10 0/2d6", sides => {
            Assert.Equal(100, sides);
            return 97;
        }));
        Assert.Throws<FormatException>(() => PercentileCheck.Sanity("80 1/101d100", _ => throw new Exception()));
        Assert.Throws<FormatException>(() => PercentileCheck.Check("101", 0, _ => throw new Exception()));
    }
}
