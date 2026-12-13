using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Framework;

namespace RumDice.Core;

public sealed class MessageProcessor(MatchCenter matchCenter, IServiceScopeFactory scopeFactory, IRumLogger logger) {
    public List<Send> Process(IReadOnlyList<Send> sends) {
        var result = new List<Send>(sends.Count);
        foreach (var send in sends) {
            if (send is not null)
                result.AddRange(Process(send));
        }
        return result;
    }

    public List<Send> Process(Send send) => Split(Expand(send.Msg), send);

    public List<Send> Split(string expandedText, Send template) =>
        MsgHelper.MakeSend(expandedText.Split("(split)").ToList(), template);

    public string Expand(string? text) {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        const string pattern = @"\{(?<name>.+?)\}";
        while (Regex.Matches(text, pattern) is { Count: > 0 } matches) {
            // 同一轮展开内，draw: 默认不放回，% 前缀允许重复。
            var drawnTable = new Dictionary<string, HashSet<string>>();
            foreach (Match match in matches) {
                string token = match.Value;
                string name = match.Groups["name"].Value;
                string replacement = name.Equals("split", StringComparison.OrdinalIgnoreCase)
                    ? "(split)"
                    : ExpandService(name, drawnTable);
                int index = text.IndexOf(token, StringComparison.Ordinal);
                if (index >= 0)
                    text = text.Remove(index, token.Length).Insert(index, replacement);
            }
        }
        return text;
    }

    private string ExpandService(string name, Dictionary<string, HashSet<string>> drawnTable) {
        string expression = name.StartsWith('%') ? name[1..] : name;
        if (!matchCenter.TryMatchInnerService(expression, out var rule))
            return string.Empty;

        try {
            for (int attempt = 1; ; attempt++) {
                using var scope = scopeFactory.CreateScope();
                var service = rule.Activator.Resolve(scope.ServiceProvider, rule.DeclaringType);
                string result = rule.Method.Invoke(service, [expression])?.ToString() ?? string.Empty;
                if (!name.StartsWith("draw:", StringComparison.Ordinal) || result.Length == 0)
                    return result;

                if (!drawnTable.TryGetValue(name, out var drawn))
                    drawnTable[name] = drawn = [];
                if (drawn.Add(result) || attempt == 10)
                    return result;
            }
        } catch (Exception ex) {
            logger.Error(ex, "内置服务调用失败");
            return string.Empty;
        }
    }
}
