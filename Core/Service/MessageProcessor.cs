using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Framework;

namespace RumDice.Core;

/// <summary>发送前展开模板中的内置服务，再按分隔符拆分消息。</summary>
public sealed class MessageProcessor(MatchCenter matchCenter, IServiceScopeFactory scopeFactory, IRumLogger logger) {
    /// <summary>同步处理一批消息，保留原始顺序。</summary>
    public List<Reply> Process(IReadOnlyList<Reply> sends) => WaitForResult(ProcessAsync(sends));

    /// <summary>同步展开并拆分单条消息。</summary>
    public List<Reply> Process(Reply send) => WaitForResult(ProcessAsync(send));

    /// <summary>同步展开模板，保留分段标记。</summary>
    public string Expand(string? text) => WaitForResult(ExpandAsync(text));

    // 已同步完成的调用直接取结果，省去 Task 分配。
    private static T WaitForResult<T>(ValueTask<T> pending) =>
        pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();

    /// <summary>按输入顺序合并每条消息展开后的分段。</summary>
    public async ValueTask<List<Reply>> ProcessAsync(IReadOnlyList<Reply> sends, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<Reply>(sends.Count);
        foreach (var send in sends) {
            if (send is not null)
                result.AddRange(await ProcessAsync(send, cancellationToken));
        }
        return result;
    }

    /// <summary>先展开模板，再处理返回文本中的分段标记。</summary>
    public async ValueTask<List<Reply>> ProcessAsync(Reply send, CancellationToken cancellationToken = default) =>
        Split(await ExpandAsync(send.Text, cancellationToken), send);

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

    /// <summary>逐轮替换模板表达式，直到结果中不再含有表达式。</summary>
    public async ValueTask<string> ExpandAsync(string? text, CancellationToken cancellationToken = default) {
        const string pattern = @"\{(?<name>.+?)\}";
        while (true) {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            var matches = Regex.Matches(text, pattern);
            if (matches.Count == 0)
                return text;

            // 同一轮内尽量避免重复抽牌，% 前缀允许重复。
            var drawnTable = new Dictionary<string, HashSet<string>>();
            foreach (Match match in matches) {
                string token = match.Value;
                string name = match.Groups["name"].Value;
                string replacement = name.Equals("split", StringComparison.OrdinalIgnoreCase)
                    ? "(split)"
                    : await ExpandServiceAsync(name, drawnTable, cancellationToken);
                int index = text.IndexOf(token, StringComparison.Ordinal);
                if (index >= 0)
                    text = text.Remove(index, token.Length).Insert(index, replacement);
            }
        }
    }

    // 调用匹配的内置服务，未匹配或执行失败时返回空串。
    private async ValueTask<string> ExpandServiceAsync(string name, Dictionary<string, HashSet<string>> drawnTable,
        CancellationToken token) {
        string expression = name.StartsWith('%') ? name[1..] : name;
        if (!matchCenter.TryMatchInline(expression, out var rule))
            return string.Empty;

        var handler = rule.Handler;
        try {
            for (int attempt = 1; ; attempt++) {
                string result = await ModuleExecutor.InvokeInlineAsync(handler, scopeFactory, expression, token);
                if (!name.StartsWith("draw:", StringComparison.Ordinal) || result.Length == 0)
                    return result;

                // 最多尝试十次，避免可选牌不足时一直重抽。
                if (!drawnTable.TryGetValue(name, out var drawn))
                    drawnTable[name] = drawn = [];
                if (drawn.Add(result) || attempt == 10)
                    return result;
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception ex) {
            logger.Error(ex, $"内置服务调用失败：{handler}");
            return string.Empty;
        }
    }
}
