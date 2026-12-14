namespace RumDice.Framework;

/// <summary>声明事件参数类型和空值处理方式。</summary>
[AttributeUsage(AttributeTargets.Field)]
internal abstract class EventParameterAttribute(Type type) : Attribute {
    internal Type Type { get; } = type;

    /// <summary>方法需要 Post 但未传入时，是否创建默认实例。</summary>
    public bool DefaultPost { get; init; }
}

/// <summary>将事件参数限制为 Post 或其子类。</summary>
internal sealed class EventParameterAttribute<TPost>() : EventParameterAttribute(typeof(TPost)) where TPost : Post { }
