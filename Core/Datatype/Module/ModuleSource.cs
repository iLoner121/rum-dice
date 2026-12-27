using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>一个来源已绑定的规则及其模块激活器。</summary>
internal sealed class ModuleSource {
    internal ModuleBundle Bundle { get; }
    internal IModuleActivator Activator { get; }

    private ModuleSource(ModuleBundle bundle, IModuleActivator activator) {
        Bundle = bundle;
        Activator = activator;
    }

    /// <summary>为新加载或重载的来源编译方法，保留原始声明。</summary>
    internal static ModuleSource Prepare(ModuleBundle bundle, IModuleActivator activator,
        ReplyRenderer renderer, ReplyNaming? naming = null, RenderLimits? limits = null) {
        var binder = new ReplyBinder(bundle.SourceId, naming ?? new(""), limits ?? new());
        string id = bundle.SourceId;

        // 同一方法的多个特性可在本次注册中共用委托。
        var handlers = new Dictionary<(Type Module, MethodInfo Method, Type? ArgumentType, bool IsCommand),
            ModuleMethod<CompiledHandler>>();

        // 消息、内置服务和监听器按声明排序，定时任务保留输入顺序。
        var bound = new ModuleBundle(id,
            bundle.MessageRuleTable
                .Select(BindMessage)
                .InDeclarationOrder(r => r.Handler)
                .ToArray(),
            bundle.InlineTable
                .Select(BindInline)
                .InDeclarationOrder(r => r.Handler)
                .ToArray(),
            bundle.EventTable
                .Select(BindEvent)
                .InDeclarationOrder(r => r.Handler)
                .ToArray(),
            bundle.TimerTable.Select(BindTimer).ToArray());
        return new(bound, activator);

        MessageRule BindMessage(MessageRule rule) {
            rule.ValidateCommand(id);
            bool command = rule.CommandForm != CommandForm.None;
            return rule with {
                SourceId = id,
                Handler = BindHandler(rule.Handler, typeof(Message), command ? "Command" : $"Message/{rule.Type}", command)
            };
        }

        InlineRule BindInline(InlineRule rule) => rule with {
            SourceId = id,
            Handler = binder.BindInline(rule.Handler, activator)
        };

        // 事件声明决定参数类型。
        EventBinding BindEvent(EventBinding binding) {
            var eventType = binding.EventType;
            if (eventType == EventType.None || !Enum.IsDefined(eventType))
                throw new InvalidOperationException($"{id} / {binding.Handler}：无效的监听事件类型：{eventType}");
            return binding with {
                SourceId = id,
                Handler = BindHandler(binding.Handler, eventType.ParameterType, eventType.Name ?? "Event")
            };
        }

        TimerRule BindTimer(TimerRule rule) => rule with {
            SourceId = id,
            Handler = BindHandler(rule.Handler, null, "Timer")
        };

        // 命令、普通匹配和消息监听都能接收 Message，只有命令可以声明 CommandInput。
        ModuleMethod<CompiledHandler> BindHandler(ModuleMethod<CompiledHandler> method, Type? argumentType,
            string entry, bool command = false) {
            var key = (method.DeclaringType, method.Method, argumentType, command);
            if (handlers.TryGetValue(key, out var handler))
                return handler;

            handler = binder.Bind(method, activator, argumentType, renderer, command, entry);
            handlers.Add(key, handler);
            return handler;
        }
    }
}
