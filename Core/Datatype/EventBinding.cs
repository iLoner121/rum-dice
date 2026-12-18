using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>关联监听事件与模块方法，同一方法可监听多个事件。</summary>
public sealed record EventBinding {
    public EventType EventType { get; init; }
    public string SourceId { get; init; }
    internal ModuleMethod<CompiledHandler> Handler { get; init; }

    public EventBinding(EventType EventType, string SourceId, Type DeclaringType, MethodInfo Method,
        IModuleActivator Activator) {
        this.EventType = EventType;
        this.SourceId = SourceId;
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

    public void Deconstruct(out EventType EventType, out string SourceId, out Type DeclaringType,
        out MethodInfo Method, out IModuleActivator Activator) {
        EventType = this.EventType;
        SourceId = this.SourceId;
        DeclaringType = this.DeclaringType;
        Method = this.Method;
        Activator = this.Activator;
    }
}
