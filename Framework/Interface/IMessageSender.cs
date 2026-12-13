namespace RumDice.Framework;

/// <summary>异步提交出站请求。完成表示已处理入队请求，不代表平台送达。</summary>
public interface IMessageSender {
    ValueTask SendMessageAsync(string message, Post sourcePost, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(Send send, CancellationToken cancellationToken = default);
    ValueTask SendMessageAsync(IReadOnlyList<Send> sends, CancellationToken cancellationToken = default);

    // 管理操作保留原包，跳过文本展开与分段。
    ValueTask SendOperationAsync(Send operation, CancellationToken cancellationToken = default);
    ValueTask SendOperationAsync(IReadOnlyList<Send> operations, CancellationToken cancellationToken = default);
}
