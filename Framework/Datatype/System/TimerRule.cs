using System.Reflection;

namespace RumDice.Framework;

/// <summary>定时方法及其触发条件，运行时计次由 TimerItem 保存。</summary>
public sealed record TimerRule {
    public string SourceId { get; init; }
    public bool IsClock { get; init; }
    public long IntervalSeconds { get; init; }
    public string? ClockTime { get; init; }
    public int RepeatCount { get; init; }
    internal ModuleMethod<CompiledHandler> Handler { get; init; }

    public TimerRule(string SourceId, Type DeclaringType, MethodInfo Method, bool IsClock, long IntervalSeconds,
        string? ClockTime, int RepeatCount, IModuleActivator Activator) {
        this.SourceId = SourceId;
        this.IsClock = IsClock;
        this.IntervalSeconds = IntervalSeconds;
        this.ClockTime = ClockTime;
        this.RepeatCount = RepeatCount;
        Handler = new ModuleMethod<CompiledHandler>(DeclaringType, Method, Activator);
    }

    // 修改方法声明时丢弃旧委托，注册时重新绑定。
    public Type DeclaringType {
        get => Handler.DeclaringType;
        init => Handler = new ModuleMethod<CompiledHandler>(value, Method, Activator);
    }

    public MethodInfo Method {
        get => Handler.Method;
        init => Handler = new ModuleMethod<CompiledHandler>(DeclaringType, value, Activator);
    }

    public IModuleActivator Activator {
        get => Handler.Activator;
        init => Handler = new ModuleMethod<CompiledHandler>(DeclaringType, Method, value);
    }

    /// <summary>校验定时方法并绑定到指定来源的激活器。</summary>
    internal ModuleMethod<CompiledHandler> Bind(string sourceId, IModuleActivator activator) =>
        Handler.Bind(activator, ModuleMethodInvoker.CompileHandler(sourceId, DeclaringType, Method, null));

    public void Deconstruct(out string SourceId, out Type DeclaringType, out MethodInfo Method,
        out bool IsClock, out long IntervalSeconds, out string? ClockTime, out int RepeatCount,
        out IModuleActivator Activator) {
        SourceId = this.SourceId;
        DeclaringType = this.DeclaringType;
        Method = this.Method;
        IsClock = this.IsClock;
        IntervalSeconds = this.IntervalSeconds;
        ClockTime = this.ClockTime;
        RepeatCount = this.RepeatCount;
        Activator = this.Activator;
    }
}
