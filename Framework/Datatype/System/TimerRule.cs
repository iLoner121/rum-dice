using System.Reflection;

namespace RumDice.Framework;

/// <summary>定时方法及其触发条件，运行时计次由 TimerItem 保存。</summary>
public sealed record TimerRule(
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    bool IsClock,
    long IntervalSeconds,
    string? ClockTime,
    int RepeatCount,
    IModuleActivator Activator) {
    internal ModuleMethod<CompiledScheduleHandler> Handler { get; init; } = new(DeclaringType, Method, Activator);

    public Type DeclaringType { get => Handler.DeclaringType; init => Handler = new(value, Method, Activator); }
    public MethodInfo Method { get => Handler.Method; init => Handler = new(DeclaringType, value, Activator); }
    public IModuleActivator Activator { get => Handler.Activator; init => Handler = new(DeclaringType, Method, value); }

    /// <summary>校验定时方法并绑定到指定来源的激活器。</summary>
    internal ModuleMethod<CompiledScheduleHandler> Bind(string sourceId, IModuleActivator activator) =>
        Handler.Bind(activator, ModuleMethodInvoker.CompileScheduleHandler(sourceId, DeclaringType, Method));
}
