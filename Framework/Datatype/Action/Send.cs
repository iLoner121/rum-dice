using System.Diagnostics.CodeAnalysis;

namespace RumDice.Framework;

/// <summary>处理方法可省略目标，主动发送必须指定目标。</summary>
public sealed record Send : BotAction {
    public required string Text { get; init; }
    public Target? Target { get; init; }
    public string? ReplyToId { get; init; }

    public Send() { }

    private Send(Send source) : base(source) {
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
