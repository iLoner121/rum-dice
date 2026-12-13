namespace RumDice.Core;

/// <summary>MatchedText 为去除首尾空白后原文中的实际命中片段，保留原始大小写。ContainsAll 返回整段原文。</summary>
public readonly record struct MatchResult(
    MessageRule Rule,
    string MatchedText);
