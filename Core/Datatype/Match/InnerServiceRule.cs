using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>将模板表达式的前缀绑定到内置服务方法。</summary>
public sealed record InnerServiceRule(
    string Prefix,
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    IModuleActivator Activator) {
    internal ModuleMethod<CompiledInnerService> Handler { get; init; } = new(DeclaringType, Method, Activator);

    public Type DeclaringType { get => Handler.DeclaringType; init => Handler = new(value, Method, Activator); }
    public MethodInfo Method { get => Handler.Method; init => Handler = new(DeclaringType, value, Activator); }
    public IModuleActivator Activator { get => Handler.Activator; init => Handler = new(DeclaringType, Method, value); }
}
