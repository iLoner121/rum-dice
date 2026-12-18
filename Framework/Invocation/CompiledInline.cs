namespace RumDice.Framework;

internal delegate ValueTask<string> CompiledInline(object service, string expression, CancellationToken token);
