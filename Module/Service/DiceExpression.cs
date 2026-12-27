using System.Globalization;
using System.Text;

namespace RumDice.Module;

/// <summary>每条消息有独立的游标和掷骰额度。随机函数接收面数，返回 1 至面数。</summary>
internal sealed class DiceExpression {
    internal const int MaxDice = 100, MaxSides = 10000, MaxLength = 128;
    private readonly string _text;
    private readonly Func<int, int> _roll;
    private readonly StringBuilder _expanded = new();
    private int _position, _dice;

    private DiceExpression(string text, Func<int, int> roll) {
        _text = text;
        _roll = roll;
    }

    internal static string Evaluate(string input, Func<int, int> roll) {
        var text = input.Trim();
        if (text.Length == 0) text = "1d100";
        if (text.Length > MaxLength) throw new FormatException($"表达式和说明合计最多 {MaxLength} 字符");
        var parser = new DiceExpression(text, roll);
        int value = parser.Sum(0);
        string formula = text[..parser._position];
        string reason = text[parser._position..].TrimStart();
        if (reason.Length > 0 && (!char.IsWhiteSpace(text[parser._position]) ||
            char.IsAsciiDigit(reason[0]) || reason[0] is '(' or ')' or '.' or '^' or '%' or '='))
            throw new FormatException("表达式有误，说明前请留空格");
        string label = reason.Length == 0 ? "" : $"【{reason}】";
        string detail = parser._dice == 0 ? "" : $" = {parser._expanded}";
        return $"{label}{formula}{detail} = {value}";
    }

    private int Sum(int depth) {
        int value = Product(depth);
        while (Take('+') || Take('-')) {
            char op = _text[_position - 1];
            int next = Product(depth);
            value = op == '+' ? checked(value + next) : checked(value - next);
        }
        return value;
    }

    private int Product(int depth) {
        int value = Factor(depth);
        while (Take('*') || Take('/')) {
            char op = _text[_position - 1];
            int next = Factor(depth);
            value = op == '*' ? checked(value * next) : value / next;
        }
        return value;
    }

    private int Factor(int depth) {
        bool negative = Take('-');
        if (!negative) Take('+');
        int value;
        if (Take('(')) {
            if (depth >= 12) throw new FormatException("括号最多嵌套 12 层");
            value = Sum(depth + 1);
            if (!Take(')')) throw new FormatException("缺少右括号");
        } else {
            SkipSpace();
            int? count = Number();
            int end = _position;
            SkipSpace();
            if (_position < _text.Length && _text[_position] is 'D' or 'd') {
                _position++;
                int afterD = _position;
                SkipSpace();
                int? sides = Number();
                if (!sides.HasValue) _position = afterD;
                value = Pool(count ?? 1, sides ?? 100);
            } else {
                _position = end;
                value = count ?? throw new FormatException("需要数字或骰子");
                _expanded.Append(value);
            }
        }
        return negative ? checked(-value) : value;
    }

    private int Pool(int count, int sides) {
        if (count < 1 || count > MaxDice - _dice || sides is < 1 or > MaxSides)
            throw new FormatException($"每次共 1–{MaxDice} 枚骰，每枚 1–{MaxSides} 面");
        _dice += count;
        int sum = 0;
        _expanded.Append('[');
        for (int i = 0; i < count; i++) {
            int face = _roll(sides);
            sum += face;
            if (i != 0) _expanded.Append('+');
            _expanded.Append(face);
        }
        _expanded.Append(']');
        return sum;
    }

    private void SkipSpace() {
        while (_position < _text.Length && char.IsWhiteSpace(_text[_position])) _position++;
    }

    private int? Number() {
        int start = _position;
        while (_position < _text.Length && char.IsAsciiDigit(_text[_position])) _position++;
        return _position == start ? null : int.Parse(_text.AsSpan(start, _position - start), CultureInfo.InvariantCulture);
    }

    // 未命中运算符时不消耗空白，保留表达式与掷骰原因的分界。
    private bool Take(char token) {
        int i = _position;
        while (i < _text.Length && char.IsWhiteSpace(_text[i])) i++;
        if (i == _text.Length || _text[i] != token) return false;
        _position = i + 1;
        _expanded.Append(token);
        return true;
    }
}
