using System.Collections;
using System.Collections.Immutable;

namespace RumDice.Framework;

/// <summary>从当前会话到顶层空间的不可变作用域链，允许同一层级类型重复。</summary>
public readonly struct ScopeChain : IReadOnlyList<Scope>, IEquatable<ScopeChain> {
    private readonly ImmutableArray<Scope> _chain;

    private ScopeChain(ReadOnlySpan<Scope> chain) {
        if (chain.IsEmpty)
            throw new ArgumentException("作用域链不能为空", nameof(chain));
        foreach (var scope in chain) {
            if (scope == default)
                throw new ArgumentException("作用域不能为空", nameof(chain));
        }
        _chain = ImmutableArray.Create(chain);
    }

    public static ScopeChain Single(Scope scope) => new([scope]);
    public static ScopeChain Create(params ReadOnlySpan<Scope> chain) => new(chain);

    public bool IsEmpty => _chain.IsDefaultOrEmpty;
    public int Count => _chain.AsSpan().Length;
    public Scope this[int index] => _chain.AsSpan()[index];
    public Scope Current => IsEmpty ? throw new InvalidOperationException("没有当前作用域") : this[0];
    public Scope Root => IsEmpty ? throw new InvalidOperationException("没有根作用域") : this[^1];

    public bool TryFind(ScopeType type, out Scope scope) {
        foreach (var item in _chain.AsSpan()) {
            if (item.Type == type) {
                scope = item;
                return true;
            }
        }
        scope = default;
        return false;
    }

    public Scope? Find(ScopeType type) => TryFind(type, out var scope) ? scope : null;

    private ImmutableArray<Scope> Chain => _chain.IsDefault ? ImmutableArray<Scope>.Empty : _chain;
    public ImmutableArray<Scope>.Enumerator GetEnumerator() => Chain.GetEnumerator();
    IEnumerator<Scope> IEnumerable<Scope>.GetEnumerator() => ((IEnumerable<Scope>)Chain).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)Chain).GetEnumerator();

    public bool Equals(ScopeChain other) => _chain.AsSpan().SequenceEqual(other._chain.AsSpan());
    public override bool Equals(object? obj) => obj is ScopeChain other && Equals(other);
    public override int GetHashCode() {
        var hash = new HashCode();
        foreach (var scope in this)
            hash.Add(scope);
        return hash.ToHashCode();
    }

    public static bool operator ==(ScopeChain left, ScopeChain right) => left.Equals(right);
    public static bool operator !=(ScopeChain left, ScopeChain right) => !left.Equals(right);
}
