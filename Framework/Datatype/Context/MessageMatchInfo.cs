namespace RumDice.Framework;

/// <summary>保留本次匹配的原始拼写。嵌套 Inline 仅继承命中文本。</summary>
public sealed class MessageMatchInfo {
    public string MatchedText { get; }
    internal CommandHit? Command { get; }

    internal MessageMatchInfo(string matchedText, CommandHit? command = null) {
        MatchedText = matchedText;
        Command = command;
    }

    internal MessageMatchInfo ForInline() => Command is null ? this : new(MatchedText);
}
