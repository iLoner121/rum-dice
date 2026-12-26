namespace RumDice.Framework;

/// <summary>按优先级同步查询覆盖文案。实现应是线程安全、无阻塞的单例。</summary>
public interface IReplyOverrideProvider {
    string Id { get; }
    int Priority { get; }
    string? Find(Post? post, Context context, Target target, ReplyDefinition definition);
}
