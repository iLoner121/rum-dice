using System.Collections.Immutable;
using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

public static class ModuleScanner {
    /// <summary>收集模块、服务实现和规则声明，方法签名留到注册时校验。</summary>
    public static ScanResult Scan(string sourceId, IEnumerable<Assembly> assemblies, IEnumerable<Type>? spiTypes = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var contracts = spiTypes?.Distinct().ToArray() ?? [];
        if (contracts.Any(t => !t.IsInterface || t.ContainsGenericParameters))
            throw new ArgumentException("SPI 契约必须是封闭的接口类型", nameof(spiTypes));

        var assemblyTable = assemblies.Distinct().ToArray();
        var serviceTable = new List<ServiceBinding>();
        var spiTable = new List<SpiBinding>();
        var rules = new RuleCollector(sourceId);
        var types = assemblyTable
            .SelectMany(GetPublicTypes)
            .Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters)
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

        foreach (var type in types) {
            // SPI 实现可以独立于模块注册。
            foreach (var contract in contracts) {
                if (contract.IsAssignableFrom(type))
                    spiTable.Add(new SpiBinding(contract, type));
            }

            var module = type.GetCustomAttribute<RumModuleAttribute>(inherit: false);
            if (module is null)
                continue;
            serviceTable.Add(new ServiceBinding(type, module.Lifetime));
            rules.ScanModule(type);
        }

        var bundle = rules.Build();
        var stats = new ScanStats(assemblyTable.Length, serviceTable.Count, bundle.MessageRuleTable.Count,
            bundle.InlineTable.Count, bundle.EventTable.Count, bundle.TimerTable.Count, spiTable.Count);
        return new ScanResult(bundle, serviceTable.AsReadOnly(), spiTable.AsReadOnly(), stats);
    }

    // 动态程序集通过可见性筛选公开类型。
    private static IEnumerable<Type> GetPublicTypes(Assembly assembly) =>
        assembly.IsDynamic ? assembly.GetTypes().Where(t => t.IsVisible) : assembly.ExportedTypes;

    private sealed class RuleCollector(string sourceId) {
        private readonly List<MessageRule> _messageTable = [];
        private readonly List<InlineRule> _inlineTable = [];
        private readonly List<EventBinding> _eventTable = [];
        private readonly List<TimerRule> _timerTable = [];

        internal ModuleBundle Build() => new(sourceId, _messageTable.AsReadOnly(), _inlineTable.AsReadOnly(),
            _eventTable.AsReadOnly(), _timerTable.AsReadOnly());

        // 读取模块的默认优先级和聊天范围，再逐个扫描方法。
        internal void ScanModule(Type type) {
            int priority = type.GetCustomAttribute<PriorityAttribute>()?.Value ?? 3;
            var scope = type.GetCustomAttribute<ChatScopeAttribute>()?.Scope ?? ChatScope.Both;
            // 静态方法也收集，避免无效声明在准备期校验前被静默忽略。
            var methods = type
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy)
                .Where(m => !m.IsSpecialName && m.DeclaringType != typeof(object))
                .OrderBy(RuleOrder.MethodSignature, StringComparer.Ordinal);
            foreach (var method in methods)
                ScanMethod(type, method, priority, scope);
        }

        // 为每个命令别名生成英文句点和中文句号两种前缀。
        private static ImmutableArray<string> ExpandCommands(string[] names) {
            var prefixes = ImmutableArray.CreateBuilder<string>(names.Length * 2);
            foreach (string name in names) {
                // 保留空词供 Prepare 统一校验，避免它被展开为合法的单字符前缀。
                if (string.IsNullOrWhiteSpace(name)) {
                    prefixes.Add(name);
                    continue;
                }
                prefixes.Add("." + name);
                prefixes.Add("。" + name);
            }
            return prefixes.ToImmutable();
        }

        // 用方法特性覆盖模块默认值，再按特性生成规则。
        private void ScanMethod(Type type, MethodInfo method, int priority, ChatScope scope) {
            var attributes = method.GetCustomAttributes(inherit: true);
            priority = attributes.OfType<PriorityAttribute>().SingleOrDefault()?.Value ?? priority;
            scope = attributes.OfType<ChatScopeAttribute>().SingleOrDefault()?.Scope ?? scope;

            foreach (var attribute in attributes) {
                switch (attribute) {
                    case CommandMatchAttribute command:
                        Add(MessageMatchType.Prefix, ExpandCommands(command.PatternTable),
                            command.CaseSensitive, command.RequireSeparator, form: CommandForm.Marked);
                        // 无前缀命令要求完整词匹配，避免误触发。
                        if (command.AllowBare)
                            Add(MessageMatchType.Prefix, [.. command.PatternTable], command.CaseSensitive, true,
                                form: CommandForm.Bare);
                        break;
                    case ExactMatchAttribute exact:
                        Add(MessageMatchType.Exact, [.. exact.PatternTable], exact.CaseSensitive);
                        break;
                    case KeyWordMatchAttribute keyword:
                        var matchType = keyword.Mode switch {
                            MatchMode.Contains => MessageMatchType.Contains,
                            MatchMode.ContainsAll => MessageMatchType.ContainsAll,
                            MatchMode.Prefix => MessageMatchType.Prefix,
                            MatchMode.Suffix => MessageMatchType.Suffix,
                            _ => (MessageMatchType)(-1)
                        };
                        Add(matchType, [.. keyword.PatternTable], keyword.CaseSensitive, keyword.WholeWord);
                        break;
                    case RegexMatchAttribute regex:
                        Add(MessageMatchType.Regex, [regex.Pattern], regex.CaseSensitive, timeout: regex.TimeoutMs);
                        break;
                    case InlineAttribute inner:
                        _inlineTable.Add(new InlineRule(inner.Prefix, sourceId, type, method,
                            DIModuleActivator.Default));
                        break;
                    case EventListenerAttribute listener:
                        _eventTable.Add(new EventBinding(listener.EventType, sourceId, type, method,
                            DIModuleActivator.Default));
                        break;
                    case ScheduleAttribute schedule:
                        _timerTable.Add(new TimerRule(sourceId, type, method, schedule.IsClock, schedule.IntervalSeconds,
                            schedule.ClockTime, schedule.RepeatCount, DIModuleActivator.Default));
                        break;
                }
            }

            void Add(MessageMatchType matchType, ImmutableArray<string> patterns, bool sensitive,
                bool wholeWord = false, int timeout = 200, CommandForm form = CommandForm.None) =>
                _messageTable.Add(new MessageRule(sourceId, type, method, DIModuleActivator.Default,
                    priority, scope, matchType, patterns, sensitive, wholeWord, timeout) { CommandForm = form });
        }
    }
}
