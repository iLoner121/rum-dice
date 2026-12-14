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
    internal static ModuleSource Prepare(ModuleBundle bundle, IModuleActivator activator) {
        string id = bundle.SourceId;

        // 同一方法的多个特性可在本次注册中共用委托。
        var handlers = new Dictionary<(Type Module, MethodInfo Method, Type ArgumentType, bool DefaultPost),
            ModuleMethod<CompiledHandler>>();

        // 消息、内置服务和监听器按声明排序，定时任务保留输入顺序。
        var bound = new ModuleBundle(id,
            bundle.MessageRuleTable
                .Select(BindMessage)
                .InDeclarationOrder(r => r.Handler)
                .ToArray(),
            bundle.InnerServiceTable
                .Select(BindInnerService)
                .InDeclarationOrder(r => r.Handler)
                .ToArray(),
            bundle.EventTable
                .Select(BindEvent)
                .InDeclarationOrder(r => r.Handler)
                .ToArray(),
            bundle.TimerTable.Select(BindTimer).ToArray());
        return new(bound, activator);

        MessageRule BindMessage(MessageRule rule) => rule with {
            SourceId = id,
            Handler = BindHandler(rule.Handler, PriorityGroup.GetMessageParameterType(id, rule))
        };

        InnerServiceRule BindInnerService(InnerServiceRule rule) => rule with {
            SourceId = id,
            Handler = rule.Handler.Bind(activator,
                ModuleMethodInvoker.CompileInnerService(id, rule.DeclaringType, rule.Method))
        };

        // 事件声明决定参数类型和是否需要补建 Post。
        EventBinding BindEvent(EventBinding binding) {
            var parameter = binding.EventType.GetEventParameter() ?? throw new InvalidOperationException(
                $"{id} / {binding.Handler}：无效的监听事件类型：{binding.EventType}");
            return binding with {
                SourceId = id,
                Handler = BindHandler(binding.Handler, parameter.Type, parameter.DefaultPost)
            };
        }

        TimerRule BindTimer(TimerRule rule) => rule with {
            SourceId = id,
            Handler = rule.Bind(id, activator)
        };

        // 参数类型或空值处理不同，必须分别校验和编译。
        ModuleMethod<CompiledHandler> BindHandler(ModuleMethod<CompiledHandler> method, Type argumentType,
            bool defaultPost = false) {
            var key = (method.DeclaringType, method.Method, argumentType, defaultPost);
            if (handlers.TryGetValue(key, out var handler))
                return handler;

            var invoker = ModuleMethodInvoker.CompileHandler(id, method.DeclaringType, method.Method, argumentType, defaultPost);
            handler = method.Bind(activator, invoker);
            handlers.Add(key, handler);
            return handler;
        }
    }
}
