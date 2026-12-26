namespace RumDice.Framework;

internal sealed record InlineBinding(string SourceId, string Prefix, ModuleMethod<CompiledInline> Handler);
