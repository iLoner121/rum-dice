using System.Collections.Immutable;
using System.Text;

namespace RumDice.Framework;

internal static class TemplateParser {
    internal static bool IsPosition(string text) => text.All(char.IsAsciiDigit);

    private static bool ValidExpression(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim().Length == text.Length &&
        !text.Any(c => c is '{' or '}' or '\u2028' or '\u2029' || char.IsControl(c));

    internal static bool ValidName(string name) => ValidExpression(name) && !name.StartsWith('%') &&
        !IsPosition(name) && !(name.Length > 1 && name[0] is '+' or '-' && IsPosition(name[1..])) &&
        !name.Equals("split", StringComparison.OrdinalIgnoreCase);

    internal static bool TryParse(string text, out TemplatePlan plan, out int errorOffset, bool legacy = false) {
        var parts = ImmutableArray.CreateBuilder<TemplatePart>();
        var literal = new StringBuilder();
        int start = 0, required = 0;
        plan = null!;
        for (int i = 0; i < text.Length; i++) {
            var c = text[i];
            if (c is not ('{' or '}')) {
                literal.Append(c);
                continue;
            }
            if (i + 1 < text.Length && text[i + 1] == c) {
                literal.Append(c);
                i++;
                continue;
            }
            errorOffset = i;
            if (c == '}')
                return false;
            Flush();
            int end = text.IndexOf('}', i + 1);
            if (end < 0)
                return false;
            string name = text[(i + 1)..end];
            if (!ValidExpression(name) || (name.StartsWith('%') && (!legacy || !ValidName(name[1..]))))
                return false;
            if (IsPosition(name)) {
                if (!int.TryParse(name, out int position) || position == int.MaxValue)
                    return false;
                required = Math.Max(required, position + 1);
            } else if (name[0] is '+' or '-' && name.Length > 1 && IsPosition(name[1..])) {
                return false;
            }
            if (name.Equals("split", StringComparison.OrdinalIgnoreCase))
                parts.Add(new(TemplatePartType.Split, "", i));
            else
                parts.Add(new(TemplatePartType.Reference, name, i));
            i = end;
            start = end + 1;
        }
        Flush();
        plan = new(parts.ToImmutable(), required);
        errorOffset = -1;
        return true;

        void Flush() {
            if (literal.Length == 0)
                return;
            parts.Add(new(TemplatePartType.Literal, literal.ToString(), start));
            literal.Clear();
        }
    }
}
