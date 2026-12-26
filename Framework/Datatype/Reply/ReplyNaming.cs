using System.Reflection;

namespace RumDice.Framework;

public sealed class ReplyNaming(string builtinNamespace) {
    internal string PathFor(string sourceId, Type type, MethodInfo method) {
        var full = type.FullName?.Replace('+', '.');
        if (string.IsNullOrEmpty(full) || type.IsGenericType || full.IndexOfAny(['/', '\\']) >= 0 ||
            method.Name.IndexOfAny(['/', '\\']) >= 0)
            throw new InvalidOperationException($"无法生成稳定的回复标识 {sourceId} / {type}.{method.Name}");
        if (sourceId != "builtin")
            return $"{Uri.EscapeDataString(sourceId)}/{full}.{method.Name}";
        if (full.StartsWith(builtinNamespace + ".", StringComparison.Ordinal))
            full = full[(builtinNamespace.Length + 1)..];
        return $"{full}.{method.Name}";
    }
}
