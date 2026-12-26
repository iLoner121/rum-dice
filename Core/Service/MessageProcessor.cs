using RumDice.Framework;

namespace RumDice.Core;

/// <summary>出站只传递成品。仅显式 Expand 入口解释模板。</summary>
public sealed class MessageProcessor(ReplyRenderer renderer) {
    /// <summary>同步处理一批消息，保留原始顺序。</summary>
    public List<Reply> Process(IReadOnlyList<Reply> replyList) => WaitForResult(ProcessAsync(replyList));

    /// <summary>同步处理单条成品消息。</summary>
    public List<Reply> Process(Reply reply) => WaitForResult(ProcessAsync(reply));

    /// <summary>同步展开模板，保留分段标记。</summary>
    public string Expand(string? text) => WaitForResult(ExpandAsync(text));

    // 已同步完成的调用直接取结果，省去 Task 分配。
    private static T WaitForResult<T>(ValueTask<T> pending) =>
        pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();

    public ValueTask<List<Reply>> ProcessAsync(IReadOnlyList<Reply> replyList, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<Reply>(replyList.Count);
        foreach (var reply in replyList) {
            if (reply != null) {
                ArgumentNullException.ThrowIfNull(reply.Text);
                result.Add(reply);
            }
        }
        return new(result);
    }

    public ValueTask<List<Reply>> ProcessAsync(Reply reply, CancellationToken cancellationToken = default) =>
        ProcessAsync([reply], cancellationToken);

    /// <summary>按 (split) 拆分文本，各段沿用原发送目标。</summary>
    public List<Reply> Split(string expandedText, Reply template) {
        var segments = new List<Reply>();
        foreach (var text in expandedText.Split("(split)")) {
            segments.Add(template with {
                Text = text,
                ReplyToId = segments.Count == 0 ? template.ReplyToId : null
            });
        }
        return segments;
    }

    public async ValueTask<string> ExpandAsync(string? text, CancellationToken cancellationToken = default) {
        var segments = await renderer.ExpandAsync(text ?? "", cancellationToken);
        return string.Join("(split)", segments);
    }
}
