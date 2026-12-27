using System.Reflection;

namespace RumDice.Framework;

/// <summary>仅在准备一个来源期间复用绑定，不跨重载持有反射对象。</summary>
internal sealed class ReplyBinder(string sourceId, ReplyNaming naming, RenderLimits limits) {
    private readonly Dictionary<(Type, MethodInfo), ReplyDefinition?> _definitions = [];
    private readonly Dictionary<(Type, MethodInfo), ModuleMethod<CompiledInline>> _inlines = [];
    private readonly Dictionary<string, (Type, MethodInfo)> _paths = new(StringComparer.Ordinal);

    internal ModuleMethod<CompiledHandler> Bind(ModuleMethod<CompiledHandler> method,
        IModuleActivator activator, Type? postType, ReplyRenderer renderer,
        bool command = false, string? entry = null) {
        var type = method.DeclaringType;
        var info = method.Method;
        var call = ModuleMethodInvoker.CompileHandler(sourceId, type, info, postType, command, entry);
        var key = (type, info);
        if (!_definitions.TryGetValue(key, out var definition)) {
            var attribute = info.GetCustomAttribute<ReplyTextAttribute>();
            var result = ModuleMethodInvoker.ResultType(info.ReturnType);
            if (attribute != null || result == typeof(ReplyData) || typeof(BotAction).IsAssignableFrom(result) ||
                typeof(IReadOnlyList<BotAction>).IsAssignableFrom(result)) {
                var id = naming.PathFor(sourceId, type, info);
                if (!_paths.TryAdd(id, key))
                    throw new InvalidOperationException($"回复标识冲突 {id}：{_paths[id]} / {key}");
                definition = new ReplyDefinition(id, attribute, limits);
            }
            _definitions.Add(key, definition);
        }
        return method.Bind(sourceId, activator, Invoke, definition, postType);

        async ValueTask<IReadOnlyList<BotAction>> Invoke(object service, Post? post, Context context,
            CancellationToken token) {
            var result = await call(service, post, context, token);
            context.Finish(CallStatusType.Completed);
            if (result.Count == 0)
                return [];

            // 先校验整批回复，再执行任何内联调用。其他动作原样保留。
            var batch = new List<BotAction>(result.Count);
            bool needsRender = false;
            foreach (var item in result) {
                if (item is Reply reply) {
                    batch.Add(reply.Bind(post as Message));
                    if (reply.Data is not { } data)
                        continue;
                    if (definition == null || definition.RequiredTable.Any(n => !data.ValueTable.ContainsKey(n)))
                        throw new RenderException(ReplyFailureType.MissingField);
                    needsRender = true;
                } else if (item != null) {
                    batch.Add(item);
                }
            }
            if (!needsRender)
                return batch;

            using var budget = renderer.CreateBudget(token);
            var ready = new List<BotAction>(batch.Count);
            for (int i = 0; i < batch.Count; i++) {
                budget.Check();
                if (batch[i] is Reply { Data: not null } reply)
                    ready.AddRange(await renderer.RenderAsync(definition!, reply, post, context, budget, i));
                else
                    ready.Add(batch[i]);
            }
            budget.Check();
            return ready;
        }
    }

    internal ModuleMethod<CompiledInline> BindInline(ModuleMethod<CompiledInline> method, IModuleActivator activator) {
        var key = (method.DeclaringType, method.Method);
        if (_inlines.TryGetValue(key, out var bound))
            return bound;
        var invoke = ModuleMethodInvoker.CompileInline(sourceId, method.DeclaringType, method.Method);
        var postType = method.Method.GetParameters()
            .Select(p => p.ParameterType)
            .FirstOrDefault(t => typeof(Post).IsAssignableFrom(t));
        bound = method.Bind(sourceId, activator, invoke, null, postType);
        _inlines.Add(key, bound);
        return bound;
    }
}
