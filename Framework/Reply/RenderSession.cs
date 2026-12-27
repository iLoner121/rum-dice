using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

/// <summary>一条数据回复的深度优先求值。null 片段是分段边界，永不重新扫描成品。</summary>
internal sealed class RenderSession(ReplyRenderer renderer, CallHistory history, Post? post, ReplyDefinition? definition,
    ReplyData? data, RenderBudget budget, IServiceScopeFactory factory, IRumLogger logger, int index) {
    private readonly HashSet<string> _fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(InlineBinding, string)> _services = [];
    private readonly Dictionary<string, (int Start, int End)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string?> _parts = [];
    private readonly HashSet<(ReplyFailureType, bool)> _reported = [];
    private sealed class AbortReply : Exception;

    internal async ValueTask<IReadOnlyList<string>> RunAsync(TemplatePlan plan, Context? owner) {
        budget.Segment();
        try {
            await EvaluateAsync(plan, owner);
        } catch (AbortReply) {
            return [];
        }
        var segments = new List<string>();
        var current = new StringBuilder();
        foreach (var part in _parts) {
            if (part != null)
                current.Append(part);
            else if (current.Length > 0) {
                segments.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0)
            segments.Add(current.ToString());
        budget.Check();
        return segments;
    }

    private void Append(string? part) {
        if (part == null)
            budget.Segment();
        else
            budget.Append(part.Length);
        _parts.Add(part);
    }

    private async ValueTask EvaluateAsync(TemplatePlan plan, Context? owner) {
        foreach (var part in plan.PartTable) {
            budget.Node();
            switch (part.Type) {
                case TemplatePartType.Literal:
                    Append(part.Text);
                    break;
                case TemplatePartType.Split:
                    Append(null);
                    break;
                case TemplatePartType.Reference:
                    string name = part.Text;
                    if (TemplateParser.IsPosition(name))
                        name = definition!.RequiredTable[int.Parse(name)];
                    if (data != null && data.ValueTable.TryGetValue(name, out var field))
                        await FieldAsync(name, field, part, owner);
                    else
                        await ServiceAsync(name, part, owner);
                    break;
            }
        }
    }

    private async ValueTask FieldAsync(string name, ReplyData.Value value, TemplatePart part, Context? owner) {
        if (_cache.TryGetValue(name, out var range)) {
            for (int i = range.Start; i < range.End; i++) {
                budget.Node();
                Append(_parts[i]);
            }
            return;
        }
        if (!_fields.Add(name)) {
            Fail(ReplyFailureType.Cycle, part, owner);
            return;
        }
        try {
            RenderBudget.Require(_fields.Count + _services.Count <= budget.Limits.Depth);
            int start = _parts.Count;
            await WriteValueAsync(value, part, owner);
            _cache.Add(name, (start, _parts.Count));
        } finally {
            _fields.Remove(name);
        }
    }

    private async ValueTask WriteValueAsync(ReplyData.Value value, TemplatePart part, Context? owner) {
        if (!value.IsTemplate) {
            Append(value.Text);
            return;
        }
        RenderBudget.Require(value.Text.Length <= budget.Limits.TemplateLength);
        if (!TemplateParser.TryParse(value.Text, out var nested, out _) ||
            nested.RequiredCount > (definition?.RequiredTable.Length ?? 0)) {
            Fail(ReplyFailureType.InvalidCandidate, part, owner);
            return;
        }
        await EvaluateAsync(nested, owner);
    }

    private async ValueTask ServiceAsync(string name, TemplatePart part, Context? owner) {
        var expression = name.StartsWith('%') ? name[1..] : name;
        var binding = renderer.Catalog.Resolve(expression);
        if (binding == null) {
            Fail(ReplyFailureType.UnknownReference, part, owner);
            return;
        }
        var handler = binding.Handler;
        if (handler.RequiredPostType is { } type && !type.IsInstanceOfType(post)) {
            Fail(ReplyFailureType.MissingSource, part, owner);
            return;
        }
        var key = (binding, expression[binding.Prefix.Length..]);
        if (!_services.Add(key)) {
            Fail(ReplyFailureType.Cycle, part, owner);
            return;
        }
        try {
            RenderBudget.Require(_fields.Count + _services.Count <= budget.Limits.Depth);
            budget.Call();
            var child = history.Enter(CallType.Inline, handler.HandlerId, new() {
                [nameof(Call.InlineName)] = binding.Prefix,
                [nameof(Context.InlineExpression)] = expression,
                [nameof(Context.Match)] = owner?.Match?.ForInline()
            }, owner);
            ReplyData? result;
            try {
                result = await ModuleExecutor.InvokeInlineAsync(handler, factory, post, expression, child, budget.Token);
            } catch (Exception) {
                budget.Check();
                Fail(ReplyFailureType.InlineFailure, part, child, error: true);
                return;
            }
            budget.Check();
            if (result == null)
                Fail(ReplyFailureType.InlineFailure, part, child);
            else if (result.ValueTable.Count != 1 || !result.ValueTable.TryGetValue("result", out var value))
                Fail(ReplyFailureType.InvalidInlineResult, part, child);
            else
                await WriteValueAsync(value, part, child);
        } finally {
            _services.Remove(key);
        }
    }

    private void Fail(ReplyFailureType type, TemplatePart part, Context? owner, bool error = false) {
        if (_reported.Add((type, error))) {
            string log = $"{type} trace={history.TraceId} id={owner?.Current.Id} handler={owner?.Current.HandlerId} item={index} offset={part.Offset}";
            if (error)
                logger.Error(new RenderException(type), log);
            else
                logger.Warn("Reply", log);
        }
        if (definition?.OnInlineFailure == InlineFailure.Abort)
            throw new AbortReply();
        Append("{" + part.Text + "}");
    }
}
