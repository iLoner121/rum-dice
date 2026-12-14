using System.Collections.Immutable;
using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>描述消息的匹配条件及命中后调用的模块方法。</summary>
public sealed record MessageRule(
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    IModuleActivator Activator,
    int Priority,
    ChatScope Scope,
    MessageMatchType Type,
    ImmutableArray<string> PatternTable,
    bool CaseSensitive = false,
    bool WholeWord = false,
    int TimeoutMs = 200) {
    internal ModuleMethod<CompiledHandler> Handler { get; init; } = new(DeclaringType, Method, Activator);

    // 修改方法信息时重建声明，避免沿用旧委托。
    public Type DeclaringType { get => Handler.DeclaringType; init => Handler = new(value, Method, Activator); }
    public MethodInfo Method { get => Handler.Method; init => Handler = new(DeclaringType, value, Activator); }
    public IModuleActivator Activator { get => Handler.Activator; init => Handler = new(DeclaringType, Method, value); }
}
