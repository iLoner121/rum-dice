using System.Collections.Immutable;

namespace RumDice.Framework;

public sealed class ReplyDefinition {
    public string Id { get; }
    public string DefaultText { get; }
    public ImmutableArray<string> RequiredTable { get; }
    public InlineFailure OnInlineFailure { get; }
    internal TemplatePlan Plan { get; }
    internal bool IsFallback { get; }

    internal ReplyDefinition(string id, ReplyTextAttribute? attribute, RenderLimits limits) {
        Id = id;
        IsFallback = attribute == null;
        DefaultText = attribute is null ? "{result}" : attribute.Template;
        RequiredTable = attribute?.RequiredTable ?? [];
        OnInlineFailure = attribute?.OnInlineFailure ?? InlineFailure.KeepOriginal;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Enum.IsDefined(OnInlineFailure) || RequiredTable.Any(n => !TemplateParser.ValidName(n) || !names.Add(n)))
            throw new InvalidOperationException($"InvalidDefinition {id} 必填字段或失败策略无效");
        int offset = 0;
        if (string.IsNullOrWhiteSpace(DefaultText) || DefaultText.Length > limits.TemplateLength ||
            !TemplateParser.TryParse(DefaultText, out var plan, out offset) || plan.RequiredCount > RequiredTable.Length)
            throw new InvalidOperationException($"InvalidDefinition {id} 模板无效，位置 {offset}");
        Plan = plan;
    }
}
