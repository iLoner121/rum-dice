namespace RumDice.Framework;

/// <summary>所属平台由上报的 Connection 确定。</summary>
public readonly record struct Scope {
    public ScopeType Type { get; }
    public string Id { get; }

    [System.Text.Json.Serialization.JsonConstructor]
    public Scope(ScopeType type, string id) {
        if (type == ScopeType.None || !Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type));
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Type = type;
        Id = id;
    }
}
