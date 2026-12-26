using RumDice.Framework;

namespace RumDice.Tests;

internal sealed class TestReplyProvider(string id, int priority,
    Func<Post?, Context, Target, ReplyDefinition, string?> find) : IReplyOverrideProvider {
    public string Id => id;
    public int Priority => priority;
    public string? Find(Post? post, Context context, Target target, ReplyDefinition definition) =>
        find(post, context, target, definition);
}
