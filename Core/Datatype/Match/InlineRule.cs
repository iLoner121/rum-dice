using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>将模板表达式的前缀绑定到内置服务方法。</summary>
public sealed record InlineRule {
    public string Prefix { get; init; }
    public string SourceId { get; init; }
    internal ModuleMethod<CompiledInline> Handler { get; init; }

    public InlineRule(string Prefix, string SourceId, Type DeclaringType, MethodInfo Method,
        IModuleActivator Activator) {
        this.Prefix = Prefix;
        this.SourceId = SourceId;
        Handler = new ModuleMethod<CompiledInline>(DeclaringType, Method, Activator);
    }

    // 修改方法声明时丢弃旧委托，注册时重新绑定。
    public Type DeclaringType {
        get => Handler.DeclaringType;
        init => Handler = new ModuleMethod<CompiledInline>(value, Method, Activator);
    }

    public MethodInfo Method {
        get => Handler.Method;
        init => Handler = new ModuleMethod<CompiledInline>(DeclaringType, value, Activator);
    }

    public IModuleActivator Activator {
        get => Handler.Activator;
        init => Handler = new ModuleMethod<CompiledInline>(DeclaringType, Method, value);
    }

    public void Deconstruct(out string Prefix, out string SourceId, out Type DeclaringType,
        out MethodInfo Method, out IModuleActivator Activator) {
        Prefix = this.Prefix;
        SourceId = this.SourceId;
        DeclaringType = this.DeclaringType;
        Method = this.Method;
        Activator = this.Activator;
    }
}
