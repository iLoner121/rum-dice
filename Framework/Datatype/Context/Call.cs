namespace RumDice.Framework;

public sealed record Call(long Id, long? ParentId, CallType Type, string HandlerId,
    string? InlineName, CallStatusType Status);
