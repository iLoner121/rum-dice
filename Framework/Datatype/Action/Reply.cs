using System.Diagnostics.CodeAnalysis;

namespace RumDice.Framework;

/// <summary>文本回复默认使用来源消息的目标，主动发送时必须指定目标。</summary>
public sealed record Reply : BotAction {
    public required string Text { get; init; }
    public Target? Target { get; init; }
    public string? ReplyToId { get; init; }

    public Reply() { }

    private Reply(Reply source) : base(source) {
        Text = source.Text;
        Target = source.Target;
        ReplyToId = source.ReplyToId;
        if (source._featureTable is not null)
            _featureTable = new(source._featureTable);
    }

    private Dictionary<Type, object>? _featureTable;

    public T? GetFeature<T>() where T : class => _featureTable?.GetValueOrDefault(typeof(T)) as T;

    public bool TryGetFeature<T>([NotNullWhen(true)] out T? feature) where T : class {
        feature = GetFeature<T>();
        return feature is not null;
    }

    public void SetFeature<T>(T feature) where T : class {
        ArgumentNullException.ThrowIfNull(feature);
        (_featureTable ??= [])[typeof(T)] = feature;
    }
}
