using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RumDice.Framework;

/// <summary>注册时校验模块方法签名并编译调用委托。</summary>
internal static class ModuleMethodInvoker {
    /// <summary>将消息和事件方法编译为返回 HandlerReply 的委托。</summary>
    internal static CompiledHandler CompileHandler(string sourceId, Type declaringType, MethodInfo method,
        Type argumentType, bool defaultPost = false) =>
        Compile<CompiledHandler>(sourceId, declaringType, method, argumentType, AdaptReply, defaultPost);

    /// <summary>编译内置服务，统一返回模板替换文本。</summary>
    internal static CompiledInnerService CompileInnerService(string sourceId, Type declaringType, MethodInfo method) =>
        Compile<CompiledInnerService>(sourceId, declaringType, method, typeof(string), AdaptInnerService);

    /// <summary>编译定时方法，兼容需要 Post 参数的旧写法。</summary>
    internal static CompiledScheduleHandler CompileScheduleHandler(string sourceId, Type declaringType, MethodInfo method) =>
        Compile<CompiledScheduleHandler>(sourceId, declaringType, method, typeof(Post), AdaptCompletion, defaultPost: true);

    // 按业务方法的签名生成直接调用和返回值转换。
    private static TDelegate Compile<TDelegate>(string sourceId, Type type, MethodInfo method, Type argumentType,
        Func<Expression, Expression?> adapt, bool defaultPost = false) where TDelegate : Delegate {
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
        var argument = Expression.Parameter(argumentType == typeof(string) ? typeof(string) : typeof(Post), "argument");
        var token = Expression.Parameter(typeof(CancellationToken), "token");
        var parameters = method.GetParameters();
        if (parameters.Length > 2)
            throw Error("最多允许一个业务参数，末尾可追加 CancellationToken");

        // 消息参数可声明为对应类型或其基类，最宽为 Post。
        var arguments = new Expression[parameters.Length];
        for (int i = 0; i < parameters.Length; i++) {
            var parameterType = parameters[i].ParameterType;
            if (parameterType.IsByRef)
                throw Error("不支持 ref、out 或 in 参数");
            if (parameterType == typeof(CancellationToken)) {
                if (i != parameters.Length - 1)
                    throw Error("CancellationToken 只能出现一次且必须位于末尾");
                arguments[i] = token;
            } else if (i != 0) {
                throw Error("第二个参数只能是 CancellationToken");
            } else if (!argument.Type.IsAssignableFrom(parameterType) || !parameterType.IsAssignableFrom(argumentType)) {
                throw Error($"框架传入 {argumentType.Name}，不支持声明 {parameterType.Name} 参数");
            } else if (argumentType == typeof(string)) {
                arguments[i] = argument;
            } else if (defaultPost) {
                // 仅在方法需要 Post 且调用方未提供时创建实例。
                arguments[i] = Expression.Coalesce(argument, Expression.New(typeof(Post)));
            } else {
                arguments[i] = Expression.Call(typeof(ModuleMethodInvoker), nameof(RequirePost), [parameterType], argument);
            }
        }

        // 按声明的返回类型选好转换方式，运行时直接执行。
        var call = Expression.Call(Expression.Convert(service, type), method, arguments);
        var body = adapt(call) ?? throw Error($"不支持返回类型 {method.ReturnType}");
        return Expression.Lambda<TDelegate>(body, service, argument, token).Compile();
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
    private static Type ResultType(Type type) {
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

    // 内置服务只接受最终结果为字符串的方法。
    private static Expression? AdaptInnerService(Expression call) =>
        ResultType(call.Type) == typeof(string)
            ? Expression.Call(typeof(ModuleMethodInvoker), nameof(Expand), null, AsValueTask(call, typeof(string)))
            : null;

    // 按返回类型区分无回复、文本、单条消息和消息列表。
    private static Expression? AdaptReply(Expression call) {
        if (AdaptCompletion(call) is { } completion)
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(NoReply), null, completion);

        var result = ResultType(call.Type);
        if (result == typeof(string))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Text), null, AsValueTask(call, result));
        if (typeof(Send).IsAssignableFrom(result))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Single), [result], AsValueTask(call, result));
        if (typeof(IReadOnlyList<Send>).IsAssignableFrom(result))
            return Expression.Call(typeof(ModuleMethodInvoker), nameof(Batch), [result], AsValueTask(call, result));
        return null;
    }

    // 显式拒绝 null Task，避免等待时才报空引用。
    private static ValueTask FromTask(Task task) =>
        new(task ?? throw new InvalidOperationException("异步处理方法返回了 null Task"));

    private static ValueTask<T> FromResultTask<T>(Task<T> task) =>
        new(task ?? throw new InvalidOperationException("异步处理方法返回了 null Task"));

    // 内置服务返回 null 时，模板替换为空串。
    private static async ValueTask<string> Expand(ValueTask<string> pending) => await pending ?? string.Empty;

    // 等待无返回值的业务方法完成。
    private static async ValueTask<HandlerReply> NoReply(ValueTask pending) {
        await pending;
        return default;
    }

    // 以下三类回复都将 null 视为无需发送。
    private static async ValueTask<HandlerReply> Text(ValueTask<string> pending) =>
        await pending is { } text ? new(HandlerReplyKind.Text, Text: text) : default;

    private static async ValueTask<HandlerReply> Single<T>(ValueTask<T> pending) where T : Send =>
        await pending is { } send ? new(HandlerReplyKind.SingleSend, Single: send) : default;

    private static async ValueTask<HandlerReply> Batch<T>(ValueTask<T> pending) where T : IReadOnlyList<Send> =>
        await pending is { } batch ? new(HandlerReplyKind.SendBatch, Batch: batch) : default;
}
