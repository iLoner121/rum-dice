using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

internal static class RuleOrder {
    // 来源内使用稳定排序，同一方法的多个特性保留声明顺序。
    internal static IOrderedEnumerable<T> InDeclarationOrder<T, TInvoker>(this IEnumerable<T> rules,
        Func<T, ModuleMethod<TInvoker>> handler) where TInvoker : Delegate =>
        rules
            .OrderBy(r => handler(r).DeclaringType.FullName, StringComparer.Ordinal)
            .ThenBy(r => MethodSignature(handler(r).Method), StringComparer.Ordinal);

    // 将参数类型计入排序键，区分同名重载。
    internal static string MethodSignature(MethodInfo method) {
        var parameters = method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name);
        return $"{method.Name}({string.Join(",", parameters)})";
    }
}
