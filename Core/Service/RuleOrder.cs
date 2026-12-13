using System.Reflection;

namespace RumDice.Core;

internal static class RuleOrder {
    // 仅对单个来源排序。稳定排序为同一方法的多个特性保留声明顺序。
    internal static IOrderedEnumerable<T> InDeclarationOrder<T>(this IEnumerable<T> rules,
        Func<T, Type> type, Func<T, MethodInfo> method) =>
        rules
            .OrderBy(
                r => type(r)?.FullName ?? throw new InvalidOperationException("规则缺少模块类型"),
                StringComparer.Ordinal)
            .ThenBy(r => MethodSignature(method(r)), StringComparer.Ordinal);

    internal static string MethodSignature(MethodInfo method) {
        if (method is null)
            throw new InvalidOperationException("规则缺少处理方法");
        var parameters = method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name);
        return $"{method.Name}({string.Join(",", parameters)})";
    }
}
