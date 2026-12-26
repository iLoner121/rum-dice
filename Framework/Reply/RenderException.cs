namespace RumDice.Framework;

internal sealed class RenderException(ReplyFailureType type) : Exception(type.ToString()) {
    internal ReplyFailureType Type { get; } = type;
}
