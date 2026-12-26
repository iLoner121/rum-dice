using System.Collections.Frozen;

namespace RumDice.Framework;

internal sealed class InlineCatalog {
    private readonly FrozenDictionary<string, InlineBinding> _names;
    private readonly InlineBinding[] _prefixes;

    internal InlineCatalog(IEnumerable<InlineBinding> bindings) {
        _names = bindings.ToFrozenDictionary(b => b.Prefix, StringComparer.OrdinalIgnoreCase);
        _prefixes = _names.Values
            .Where(b => b.Prefix.EndsWith(':'))
            .OrderByDescending(b => b.Prefix.Length)
            .ToArray();
    }

    internal InlineBinding? Resolve(string expression) =>
        _names.GetValueOrDefault(expression) ??
        _prefixes.FirstOrDefault(b => expression.StartsWith(b.Prefix, StringComparison.OrdinalIgnoreCase));
}
