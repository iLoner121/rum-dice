namespace RumDice.Framework;

/// <summary>命令入口独有的只读输入。文本视图与源消息共享存储，仅在本次调用使用。</summary>
public readonly struct CommandInput {
    /// <summary>实际命中的原文，含标点，保留大小写。</summary>
    public string MatchedText { get; }
    /// <summary>获胜别名的注册拼写，未添加命令标点。</summary>
    public string Alias { get; }
    public char? Prefix { get; }
    /// <summary>从命中结束处到消息末尾，包含分隔空白。</summary>
    public ReadOnlyMemory<char> RawArguments { get; }
    public ReadOnlyMemory<char> Arguments => RawArguments.Trim();

    private CommandInput(string text, CommandHit hit, ReadOnlyMemory<char> raw) {
        MatchedText = text;
        Alias = hit.Alias;
        Prefix = hit.Prefix;
        RawArguments = raw;
    }

    internal static CommandInput RequireCommand(Post? post, Context context) {
        if (post is not Message message || context.Current.Type != CallType.MessageMatch ||
            context.Match is not { Command: { } hit } match ||
            hit.End < match.MatchedText.Length || hit.End > message.Text.Length)
            throw new InvalidOperationException("缺少有效的命令命中信息");
        return new(match.MatchedText, hit, message.Text.AsMemory(hit.End));
    }
}
