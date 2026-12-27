using System.Collections.Immutable;
using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>描述消息的匹配条件及命中后调用的模块方法。</summary>
public sealed record MessageRule {
    public string SourceId { get; init; }
    public int Priority { get; init; }
    public ChatScope Scope { get; init; }
    public MessageMatchType Type { get; init; }
    public CommandForm CommandForm { get; init; }
    public ImmutableArray<string> PatternTable { get; init; }
    public bool CaseSensitive { get; init; }
    public bool WholeWord { get; init; }
    public int TimeoutMs { get; init; }
    internal ModuleMethod<CompiledHandler> Handler { get; init; }

    public MessageRule(string SourceId, Type DeclaringType, MethodInfo Method, IModuleActivator Activator,
        int Priority, ChatScope Scope, MessageMatchType Type, ImmutableArray<string> PatternTable,
        bool CaseSensitive = false, bool WholeWord = false, int TimeoutMs = 200) {
        this.SourceId = SourceId;
        this.Priority = Priority;
        this.Scope = Scope;
        this.Type = Type;
        this.PatternTable = PatternTable;
        this.CaseSensitive = CaseSensitive;
        this.WholeWord = WholeWord;
        this.TimeoutMs = TimeoutMs;
        Handler = new ModuleMethod<CompiledHandler>(DeclaringType, Method, Activator);
    }

    internal void ValidateCommand(string sourceId) {
        if (CommandForm == CommandForm.None) return;
        if (Type != MessageMatchType.Prefix || !Enum.IsDefined(CommandForm))
            throw new InvalidOperationException($"{sourceId} / {Handler}：命令必须使用有效的前缀形式");
        if (CommandForm == CommandForm.Bare && !WholeWord)
            throw new InvalidOperationException($"{sourceId} / {Handler}：裸命令必须要求词边界");
        if (CommandForm == CommandForm.Marked && (PatternTable.IsDefaultOrEmpty ||
            PatternTable.Any(p => string.IsNullOrEmpty(p) || p[0] is not ('.' or '。') || p.AsSpan(1).IsWhiteSpace())))
            throw new InvalidOperationException($"{sourceId} / {Handler}：命令必须包含句点和有效别名");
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
}
