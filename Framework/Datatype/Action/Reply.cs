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
    internal ReplyLink? Link { get; private init; }
    /// <summary>可选的可见引用。分段时只保留在首段。</summary>
    public string? QuoteId { get; init; }

    public Reply() { }

    [SetsRequiredMembers]
    public Reply(string text) => Text = text;

    [SetsRequiredMembers]
    public Reply(ReplyData data) => Data = data ?? throw new ArgumentNullException(nameof(data));

    internal Reply Rendered(string text, bool first) => new(text) {
        Target = Target,
        Link = Link,
        QuoteId = first ? QuoteId : null,
        _featureTable = _featureTable is null ? null : new(_featureTable)
    };

    [SetsRequiredMembers]
    private Reply(Reply source) : base(source) {
        _text = source.Text;
        Data = source.Data;
        Target = source.Target;
        QuoteId = source.QuoteId;
        Link = source.Link;
        if (source._featureTable is not null)
            _featureTable = new(source._featureTable);
    }

    // 由框架为本次调用生成副本，不能让共享模板携带上一次的关联。
    internal Reply Bind(Message? source) {
        var target = Target ?? source?.Target
            ?? throw new InvalidOperationException("没有消息来源，发送动作必须指定目标");
        var link = source?.Target == target ? source.Link : null;
        return Target == target && Link == link ? this : this with { Target = target, Link = link };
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

    internal bool HasFeature(Func<Type, bool> predicate) =>
        _featureTable?.Keys.Any(predicate) == true;
}
