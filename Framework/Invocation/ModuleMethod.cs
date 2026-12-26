using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

/// <summary>模块方法的声明信息和注册时绑定的委托。</summary>
internal sealed record ModuleMethod<TInvoker> where TInvoker : Delegate {
    public Type DeclaringType { get; }
    public MethodInfo Method { get; }
    public IModuleActivator Activator { get; private init; }
    internal string SourceId { get; private init; } = "";
    internal string HandlerId { get; private init; } = "";
    internal ReplyDefinition? Definition { get; private init; }
    internal Type? RequiredPostType { get; private init; }
    private TInvoker? Compiled { get; init; }

    public ModuleMethod(Type DeclaringType, MethodInfo Method, IModuleActivator Activator) {
        this.DeclaringType = DeclaringType;
        this.Method = Method;
        this.Activator = Activator;
    }

    /// <summary>返回绑定后的副本，避免重载影响正在执行的调用。</summary>
    internal ModuleMethod<TInvoker> Bind(string sourceId, IModuleActivator activator, TInvoker invoker,
        ReplyDefinition? definition, Type? postType) =>
        this with {
            SourceId = sourceId,
            HandlerId = definition?.Id ?? $"{sourceId}/{DeclaringType.FullName}.{Method}",
            Definition = definition,
            RequiredPostType = postType,
            Activator = activator,
            Compiled = invoker
        };

    internal bool IsBound => Compiled is not null;
    internal TInvoker Invoker => Compiled ?? throw new InvalidOperationException($"模块方法尚未绑定：{this}");

    /// <summary>从本次调用的作用域获取模块实例。</summary>
    internal object Resolve(AsyncServiceScope scope) => Activator.Resolve(scope.ServiceProvider, DeclaringType);

    // 编译产物不参与公开规则的值比较。
    public bool Equals(ModuleMethod<TInvoker>? other) =>
        other is not null && DeclaringType == other.DeclaringType && Method == other.Method &&
        EqualityComparer<IModuleActivator>.Default.Equals(Activator, other.Activator);

    public override int GetHashCode() => HashCode.Combine(DeclaringType, Method, Activator);

    public override string ToString() => $"{DeclaringType?.FullName}.{Method?.Name}";
}
