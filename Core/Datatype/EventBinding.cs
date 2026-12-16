using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>关联监听事件与模块方法，同一方法可监听多个事件。</summary>
public sealed record EventBinding(
    EventType EventType,
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    IModuleActivator Activator) {
    internal ModuleMethod<CompiledHandler> Handler { get; init; } = new(DeclaringType, Method, Activator);

    public Type DeclaringType { get => Handler.DeclaringType; init => Handler = new(value, Method, Activator); }
    public MethodInfo Method { get => Handler.Method; init => Handler = new(DeclaringType, value, Activator); }
    public IModuleActivator Activator { get => Handler.Activator; init => Handler = new(DeclaringType, Method, value); }
}
