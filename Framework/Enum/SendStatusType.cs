namespace RumDice.Framework;

public enum SendStatusType {
    Sent,
    Rejected,
    RateLimited,
    Disconnected,
    TransientFailure,
    Unknown
}
