using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RumDice.Framework;

/// <summary>注册时校验模块方法签名并编译调用委托。</summary>
internal static class ModuleMethodInvoker {
    /// <summary>消息、监听和定时方法统一返回动作列表。只有消息来源提供文本发送目标。</summary>
    internal static CompiledHandler CompileHandler(string sourceId, Type declaringType, MethodInfo method,
        Type? argumentType, bool command = false, string? entry = null) =>
        Compile<CompiledHandler>(sourceId, declaringType, method, argumentType,
            call => AdaptActions(call, argumentType == typeof(Message)), command, entry);

    /// <summary>编译内置服务，统一返回模板替换文本。</summary>
    internal static CompiledInline CompileInline(string sourceId, Type declaringType, MethodInfo method) =>
        Compile<CompiledInline>(sourceId, declaringType, method, typeof(string), AdaptInline);

    // 按业务方法的签名生成直接调用和返回值转换。
    private static TDelegate Compile<TDelegate>(string sourceId, Type type, MethodInfo method, Type? argumentType,
        Func<Expression, Expression?> adapt, bool command = false, string? entry = null) where TDelegate : Delegate {
        InvalidOperationException Error(string reason) =>
            new($"{sourceId} / {type?.FullName ?? "<缺少模块类型>"}.{method?.Name ?? "<缺少处理方法>"}：{reason}");

        // 只接受可在模块实例上调用且能确认执行完成的方法。
        if (type is null || method is null)
            throw Error("必须指定模块类型和处理方法");
        if (method.IsStatic)
            throw Error("不支持静态方法");
        if (type.ContainsGenericParameters || method.ContainsGenericParameters)
            throw Error("不支持开放泛型");
        if (method.DeclaringType is null || !method.DeclaringType.IsAssignableFrom(type))
            throw Error("处理方法与模块类型不兼容");
        if (method.ReturnType == typeof(void) && method.IsDefined(typeof(AsyncStateMachineAttribute), false))
            throw Error("不支持 async void，请返回 Task 或 ValueTask");

        // 委托的参数固定，业务方法只接收自己声明的部分。
        var service = Expression.Parameter(typeof(object), "service");
        bool inline = argumentType == typeof(string);
        var post = Expression.Parameter(typeof(Post), "post");
        var context = Expression.Parameter(typeof(Context), "context");
        var text = Expression.Parameter(typeof(string), "expression");
        var token = Expression.Parameter(typeof(CancellationToken), "token");
        var parameters = method.GetParameters();
        var arguments = new Expression[parameters.Length];
        entry ??= inline ? "Inline" : argumentType?.Name ?? "Start/Timer";
        HashSet<Type> seen = [];
        for (int i = 0; i < parameters.Length; i++) {
            var declared = parameters[i].ParameterType;
            var category = typeof(Post).IsAssignableFrom(declared) ? typeof(Post) : declared;
            string location = $"{entry} 参数 {i + 1}";
            if (declared.IsByRef)
                throw Error($"{location} 不支持 ref、out 或 in 参数");
            if (!seen.Add(category))
                throw Error($"{location} 最多允许一个 {category.Name}");
            if (category == typeof(CancellationToken)) {
                if (i != parameters.Length - 1)
                    throw Error($"{location} CancellationToken 只能出现一次且必须位于末尾");
                arguments[i] = token;
            } else if (category == typeof(Context)) {
                arguments[i] = context;
            } else if (category == typeof(CommandInput)) {
                if (!command)
                    throw Error($"{location} 仅命令入口可声明 CommandInput");
                arguments[i] = Expression.Call(typeof(CommandInput), nameof(CommandInput.RequireCommand), null, post, context);
            } else if (inline && category == typeof(string)) {
                arguments[i] = text;
            } else if (category == typeof(Post) && (inline || argumentType != null && declared.IsAssignableFrom(argumentType))) {
                arguments[i] = Expression.Call(typeof(ModuleMethodInvoker), nameof(RequirePost), [declared], post);
            } else {
                throw Error($"{location} 不支持 {declared.Name}，请检查来源、Context 和末尾取消令牌");
            }
        }

        // 按声明的返回类型选好转换方式，运行时直接执行。
        var call = Expression.Call(Expression.Convert(service, type), method, arguments);
        var body = adapt(call) ?? throw Error($"不支持返回类型 {method.ReturnType}");
        return Expression.Lambda<TDelegate>(body, inline ? [service, post, text, context, token] : [service, post, context, token]).Compile();
    }

    // 调用时检查实际对象是否符合方法声明。
    private static T RequirePost<T>(Post? post) where T : Post =>
        post as T ?? throw new InvalidOperationException($"期望参数类型为 {typeof(T).Name}，实际为 {post?.GetType().Name ?? "null"}");

    // 将 void、Task 和 ValueTask 统一为无返回值的异步调用。
    private static Expression? AdaptCompletion(Expression call) {
        if (call.Type == typeof(void))
            return Expression.Block(call, Expression.Default(typeof(ValueTask)));
        if (call.Type == typeof(Task))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(FromTask), null, call);
        return call.Type == typeof(ValueTask) ? call : null;
    }

    // 取出 Task 和 ValueTask 的结果类型，同步类型原样返回。
    internal static Type ResultType(Type type) {
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) ||
            type.GetGenericTypeDefinition() == typeof(ValueTask<>)))
            return type.GetGenericArguments()[0];
        return type;
    }

    // 把同步值和 Task<T> 转成 ValueTask<T>。
    private static Expression AsValueTask(Expression call, Type result) {
        if (call.Type == result)
            return Expression.Call(typeof(ValueTask), nameof(ValueTask.FromResult), [result], call);
        if (call.Type.GetGenericTypeDefinition() == typeof(Task<>))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(FromResultTask), [result], call);
        return call;
    }

    private static Expression? AdaptInline(Expression call) {
        var result = ResultType(call.Type);
        if (result == typeof(ReplyData))
            return AsValueTask(call, result);
        return result == typeof(string)
            ? Expression.Call(typeof(ModuleMethodInvoker), nameof(Expand), null, AsValueTask(call, result))
            : null;
    }

    // 只识别动作基类和列表，具体子类由 ActionExecutor 分发。
    private static Expression? AdaptActions(Expression call, bool allowText) {
        if (AdaptCompletion(call) is { } completion)
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(NoActions), null, completion);

        var result = ResultType(call.Type);
        if (allowText && result == typeof(ReplyData))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Data), null, AsValueTask(call, result));
        if (allowText && result == typeof(string))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Text), null, AsValueTask(call, result));
        if (typeof(BotAction).IsAssignableFrom(result))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Single), [result], AsValueTask(call, result));
        if (typeof(IReadOnlyList<BotAction>).IsAssignableFrom(result))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Batch), [result], AsValueTask(call, result));
        return null;
    }

    // 显式拒绝 null Task，避免等待时才报空引用。
    private static ValueTask FromTask(Task task) =>
        new(task ?? throw new InvalidOperationException("异步处理方法返回了 null Task"));

    private static ValueTask<T> FromResultTask<T>(Task<T> task) =>
        new(task ?? throw new InvalidOperationException("异步处理方法返回了 null Task"));

    private static async ValueTask<ReplyData?> Expand(ValueTask<string> pending) =>
        await pending is { } text ? ReplyData.From(text) : null;

    private static async ValueTask<IReadOnlyList<BotAction>> Data(ValueTask<ReplyData> pending) =>
        await pending is { } data ? [new Reply(data)] : [];

    private static async ValueTask<IReadOnlyList<BotAction>> NoActions(ValueTask pending) {
        await pending;
        return [];
    }

    // 空结果不产生动作，文本沿用消息的默认目标。
    private static async ValueTask<IReadOnlyList<BotAction>> Text(ValueTask<string> pending) =>
        await pending is { } text ? [new Reply { Text = text }] : [];

    private static async ValueTask<IReadOnlyList<BotAction>> Single<T>(ValueTask<T> pending) where T : BotAction =>
        await pending is { } action ? [action] : [];

    private static async ValueTask<IReadOnlyList<BotAction>> Batch<T>(ValueTask<T> pending)
        where T : IReadOnlyList<BotAction> =>
        await pending is { } actions ? actions : [];
}
