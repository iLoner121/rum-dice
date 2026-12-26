using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Framework;

namespace RumDice.Module;

[RumModule(ServiceLifetime.Singleton)]
public sealed class DeckManager(DataCenter dataCenter, IRumLogger logger) {
    private readonly record struct Entry(string Text, bool IsTemplate);
    private sealed record Card(string Text, bool IsTemplate, long UpperBound);
    private sealed record DeckIndex(Dictionary<string, Card[]> Cards, string Names, int Count);
    private static readonly Regex Weight = new(@"\((-?[0-9]+)%\)", RegexOptions.NonBacktracking);
    private volatile DeckIndex _index = new(new(StringComparer.Ordinal), "", 0);

    // 从同一份扫描快照建立可供命令和 Inline 共用的索引，不回写汇总文件。
    [EventListener(EventType.Start)]
    public void Initialize() {
        var merged = new Dictionary<string, HashSet<Entry>>(StringComparer.Ordinal);
        foreach (var source in dataCenter.ReadFilesByType<Deck>()) {
            Merge(source.table, false);
            Merge(source.Templates, true);
        }

        void Merge(Dictionary<string, List<string>>? table, bool isTemplate) {
            if (table is null)
                return;
            foreach (var (name, values) in table) {
                if (string.IsNullOrWhiteSpace(name) || values is null)
                    continue;
                if (!merged.TryGetValue(name, out var entries))
                    merged.Add(name, entries = new());
                foreach (var value in values)
                    entries.Add(new(value, isTemplate));
            }
        }

        var decks = new Dictionary<string, Card[]>(StringComparer.Ordinal);
        foreach (var (name, values) in merged) {
            var cards = Compile(values);
            if (cards.Length == 0) {
                logger.Warn("DeckManager", "牌堆为空或权重无效，已跳过");
                continue;
            }
            decks.Add(name, cards);
        }
        var names = decks.Keys.Where(name => !name.StartsWith('_')).ToArray();
        _index = new(decks, string.Join("\n", names), names.Length);
    }

    private static Card[] Compile(HashSet<Entry> values) {
        long total = 0;
        var cards = new List<Card>();
        foreach (var (value, isTemplate) in values) {
            if (string.IsNullOrEmpty(value))
                continue;
            var match = Weight.Match(value);
            int weight = 1;
            if (match.Success && (!int.TryParse(match.Groups[1].Value, out weight) || weight < 0))
                return [];
            if (weight == 0)
                continue;
            var text = match.Success ? value.Remove(match.Index, match.Length) : value;
            if (text.Length == 0)
                continue;
            total += weight;
            cards.Add(new Card(text, isTemplate, total));
        }
        return cards.ToArray();
    }

    private static ReplyData Draw(Card[] cards) {
        long value = Random.Shared.NextInt64(cards[^1].UpperBound);
        var card = cards.First(candidate => value < candidate.UpperBound);
        return card.IsTemplate ? ReplyData.Template(card.Text) : ReplyData.From(card.Text);
    }

    [ExactMatch("deck", "牌堆")]
    [KeyWordMatch("decklist", "显示牌堆", Mode = MatchMode.Contains, WholeWord = true)]
    [ReplyText("目前共有 {count} 副牌堆。\n{decks}", "decks", "count")]
    public Reply DeckList() {
        var index = _index;
        if (index.Count == 0)
            return new Reply("暂无可用牌堆。");
        return new Reply(ReplyData.From(("decks", index.Names), ("count", index.Count.ToString(CultureInfo.InvariantCulture))));
    }

    [CommandMatch("draw", AllowBare = true)]
    [ReplyText("抽牌结果：{result}", "result", "deck")]
    public Reply DrawCard(Message message, Context context) {
        int start = context.Match?.ArgumentStart ?? throw new InvalidOperationException("缺少抽牌命令命中位置");
        string name = message.Text[start..].Trim();
        if (name.StartsWith('%'))
            name = name[1..];
        if (!_index.Cards.TryGetValue(name, out var cards))
            return new Reply("没有这个名字的牌堆哦");
        return new Reply(Draw(cards).With("deck", name));
    }

    [Inline("draw:")]
    public ReplyData? DrawInline(string expression) {
        var name = expression["draw:".Length..].TrimStart(' ');
        var decks = _index.Cards;
        if (decks.TryGetValue(name, out var cards) || (!name.StartsWith('_') && decks.TryGetValue("_" + name, out cards)))
            return Draw(cards);
        return null;
    }
}
