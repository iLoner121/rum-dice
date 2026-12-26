using System.Reflection;

namespace RumDice.Framework;

/// <summary>仅在准备一个来源期间复用绑定，不跨重载持有反射对象。</summary>
internal sealed class ReplyBinder(string sourceId, ReplyNaming naming, RenderLimits limits) {
    private readonly Dictionary<(Type, MethodInfo), ReplyDefinition?> _definitions = [];
    private readonly Dictionary<(Type, MethodInfo), ModuleMethod<CompiledInline>> _inlines = [];
    private readonly Dictionary<string, (Type, MethodInfo)> _paths = new(StringComparer.Ordinal);

    internal ModuleMethod<CompiledHandler> Bind(ModuleMethod<CompiledHandler> method,
        IModuleActivator activator, Type? postType) {
        var type = method.DeclaringType;
        var info = method.Method;
        var invoke = ModuleMethodInvoker.CompileHandler(sourceId, type, info, postType);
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
        return method.Bind(sourceId, activator, invoke, definition, postType);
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
