using System.Collections.Immutable;
using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

public static class ModuleScanner {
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
            bundle.InnerServiceTable.Count, bundle.EventTable.Count, bundle.TimerTable.Count, spiTable.Count);
        return new ScanResult(bundle, serviceTable.AsReadOnly(), spiTable.AsReadOnly(), stats);
    }

    private static IEnumerable<Type> GetPublicTypes(Assembly assembly) =>
        assembly.IsDynamic ? assembly.GetTypes().Where(t => t.IsVisible) : assembly.ExportedTypes;

    private sealed class RuleCollector(string sourceId) {
        private readonly List<MessageRule> _messageTable = [];
        private readonly List<InnerServiceRule> _innerServiceTable = [];
        private readonly List<EventBinding> _eventTable = [];
        private readonly List<TimerRule> _timerTable = [];

        internal ModuleBundle Build() => new(sourceId, _messageTable.AsReadOnly(), _innerServiceTable.AsReadOnly(),
            _eventTable.AsReadOnly(), _timerTable.AsReadOnly());

        internal void ScanModule(Type type) {
            int priority = type.GetCustomAttribute<PriorityAttribute>()?.Value ?? 3;
            var scope = type.GetCustomAttribute<ChatScopeAttribute>()?.Scope ?? ChatScope.Both;
            var methods = type
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => !m.IsSpecialName && m.DeclaringType != typeof(object))
                .OrderBy(RuleOrder.MethodSignature, StringComparer.Ordinal);
            foreach (var method in methods)
                ScanMethod(type, method, priority, scope);
        }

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

        private void ScanMethod(Type type, MethodInfo method, int priority, ChatScope scope) {
            var attributes = method.GetCustomAttributes(inherit: true);
            priority = attributes.OfType<PriorityAttribute>().SingleOrDefault()?.Value ?? priority;
            scope = attributes.OfType<ChatScopeAttribute>().SingleOrDefault()?.Scope ?? scope;

            foreach (var attribute in attributes) {
                switch (attribute) {
                    case CommandMatchAttribute command:
                        Add(MessageMatchType.Prefix, ExpandCommands(command.PatternTable),
                            command.CaseSensitive, command.RequireSeparator);
                        if (command.AllowBare)
                            Add(MessageMatchType.Prefix, [.. command.PatternTable], command.CaseSensitive, true);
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
                    case InnerServiceAttribute inner:
                        _innerServiceTable.Add(new(inner.Prefix, sourceId, type, method, DIModuleActivator.Default));
                        break;
                    case EventListenerAttribute listener:
                        _eventTable.Add(new(listener.EventType, sourceId, type, method, DIModuleActivator.Default));
                        break;
                    case ScheduleAttribute schedule:
                        _timerTable.Add(new(sourceId, type, method, schedule.IsClock, schedule.IntervalSeconds,
                            schedule.ClockTime, schedule.RepeatCount, DIModuleActivator.Default));
                        break;
                }
            }

            void Add(MessageMatchType matchType, ImmutableArray<string> patterns, bool sensitive,
                bool wholeWord = false, int timeout = 200) =>
                _messageTable.Add(new(sourceId, type, method, DIModuleActivator.Default, priority, scope, matchType, patterns,
                    sensitive, wholeWord, timeout));
        }
    }
}
