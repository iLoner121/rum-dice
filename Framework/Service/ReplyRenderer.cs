using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

public sealed class ReplyRenderer(IEnumerable<IReplyOverrideProvider> providers, IServiceScopeFactory factory,
    RenderLimits limits, IRumLogger logger, ReplyTextStore texts) {
    internal volatile InlineCatalog Catalog = new([]);
    private readonly IReplyOverrideProvider[] _providers = Order(providers);

    private static IReplyOverrideProvider[] Order(IEnumerable<IReplyOverrideProvider> providers) {
        var ordered = providers
            .OrderBy(p => p.Priority)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in ordered) {
            if (string.IsNullOrWhiteSpace(provider.Id) || !ids.Add(provider.Id))
                throw new InvalidOperationException("回复词提供者标识为空或重复");
        }
        return ordered;
    }

    internal async ValueTask<IReadOnlyList<string>> ExpandAsync(string text, CancellationToken token) {
        var history = new CallHistory(DispatchType.Inline, limits.History);
        token.ThrowIfCancellationRequested();
        using var budget = new RenderBudget(limits, token);
        RenderBudget.Require(text.Length <= limits.TemplateLength);
        if (!TemplateParser.TryParse(text, out var plan, out int offset, legacy: true) || plan.RequiredCount != 0) {
            logger.Warn("Reply", $"InvalidCandidate trace={history.TraceId} offset={offset}");
            return [text];
        }
        var render = new RenderSession(this, history, null, null, null, budget, factory, logger, 0);
        return await render.RunAsync(plan, null);
    }

    internal RenderBudget CreateBudget(CancellationToken token) => new(limits, token);

    internal async ValueTask<IReadOnlyList<Reply>> RenderAsync(ReplyDefinition definition, Reply reply, Post? post,
        Context context, RenderBudget budget, int index) {
        var plan = Select(definition, post, context, reply.Target!, budget, index) ?? texts.Resolve(definition);
        if (definition.IsFallback && ReferenceEquals(plan, definition.Plan) && !reply.Data!.ValueTable.ContainsKey("result")) {
            logger.Warn("Reply", $"MissingField trace={context.TraceId} handler={definition.Id} item={index}");
            return [];
        }
        var render = new RenderSession(this, context.History, post, definition, reply.Data, budget, factory, logger, index);
        var segments = await render.RunAsync(plan, context);
        return segments.Select((text, i) => reply.Rendered(text, i == 0)).ToArray();
    }

    private TemplatePlan? Select(ReplyDefinition definition, Post? post, Context context, Target target,
        RenderBudget budget, int index) {
        bool warned = false;
        foreach (var provider in _providers) {
            budget.Check();
            string? text;
            try {
                text = provider.Find(post, context, target, definition);
            } catch (Exception) {
                text = "";
            }
            budget.Check();
            if (text == null)
                continue;
            int offset = 0;
            if (!string.IsNullOrWhiteSpace(text) && text.Length <= limits.TemplateLength &&
                TemplateParser.TryParse(text, out var plan, out offset) && plan.RequiredCount <= definition.RequiredTable.Length)
                return plan;
            if (!warned)
                logger.Warn("Reply", $"InvalidCandidate trace={context.TraceId} handler={definition.Id} item={index} offset={offset}");
            warned = true;
        }
        return null;
    }
}
