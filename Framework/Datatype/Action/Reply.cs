using System.Diagnostics.CodeAnalysis;

namespace RumDice.Framework;

/// <summary>文本回复默认使用来源消息的目标，主动发送时必须指定目标。</summary>
public sealed record Reply : BotAction {
    private readonly string? _text;
    public required string? Text {
        get => _text;
        init {
            if (Data != null)
                throw new InvalidOperationException("数据回复不能同时指定文本");
            _text = value ?? throw new ArgumentNullException(nameof(value));
        }
    }
    public ReplyData? Data { get; }
    public Target? Target { get; init; }
    public string? ReplyToId { get; init; }

    public Reply() { }

    [SetsRequiredMembers]
    public Reply(string text) => Text = text;

    [SetsRequiredMembers]
    public Reply(ReplyData data) => Data = data ?? throw new ArgumentNullException(nameof(data));

    internal Reply Rendered(string text, bool first) => new(text) {
        Target = Target,
        ReplyToId = first ? ReplyToId : null,
        _featureTable = _featureTable is null ? null : new(_featureTable)
    };

    [SetsRequiredMembers]
    private Reply(Reply source) : base(source) {
        _text = source.Text;
        Data = source.Data;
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
