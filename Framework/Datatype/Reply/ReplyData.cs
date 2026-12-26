using System.Collections.Immutable;

namespace RumDice.Framework;

/// <summary>业务字段默认为原文。仅对可信内容使用 Template 或 WithTemplate。</summary>
public sealed class ReplyData {
    internal readonly record struct Value(string Text, bool IsTemplate);
    internal ImmutableDictionary<string, Value> ValueTable { get; }

    private ReplyData(ImmutableDictionary<string, Value> values) => ValueTable = values;
    private static readonly ReplyData Empty = new(ImmutableDictionary.Create<string, Value>(StringComparer.OrdinalIgnoreCase));

    public static ReplyData From(string result) => Empty.With("result", result);
    public static ReplyData Template(string result) => Empty.WithTemplate("result", result);
    public static ReplyData From(params (string Name, string Value)[] values) {
        ArgumentNullException.ThrowIfNull(values);
        var result = Empty;
        foreach (var (name, value) in values)
            result = result.With(name, value);
        return result;
    }

    public ReplyData With(string name, string value) => Add(name, value, false);
    public ReplyData WithTemplate(string name, string template) => Add(name, template, true);

    private ReplyData Add(string name, string text, bool template) {
        ArgumentNullException.ThrowIfNull(text);
        if (!TemplateParser.ValidName(name) || ValueTable.ContainsKey(name))
            throw new ArgumentException("字段名无效或重复", nameof(name));
        return new(ValueTable.Add(name, new(text, template)));
    }
}
