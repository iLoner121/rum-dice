namespace RumDice.Framework;

internal enum ReplyFailureType {
    InvalidDefinition,
    InvalidCandidate,
    MissingSource,
    MissingField,
    UnknownReference,
    Cycle,
    InvalidInlineResult,
    InlineFailure,
    LimitExceeded,
    Timeout
}
