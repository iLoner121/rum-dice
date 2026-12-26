namespace RumDice.Framework;

internal delegate ValueTask<ReplyData?> CompiledInline(object service, Post? post, string expression, Context context, CancellationToken token);
