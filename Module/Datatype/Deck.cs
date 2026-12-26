using RumDice.Framework;

namespace RumDice.Module;

[DataFileType("Deck")]
public sealed class Deck : StringListMap {
    /// <summary>仅此表中的可信牌面允许继续展开，普通 table 保持原文。</summary>
    public Dictionary<string, List<string>> Templates { get; init; } = new();
}
