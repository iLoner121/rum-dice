namespace RumDice.Framework;

/// <summary>平台适配器单次发送的结构化结果。</summary>
public sealed record SendResult(
    SendStatusType Status,
    string? MessageId = null,
    string? Reason = null,
    TimeSpan? RetryAfter = null) {
    public static SendResult Sent(string messageId) {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        return new(SendStatusType.Sent, MessageId: messageId);
    }

    public static SendResult Rejected(string reason) {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(SendStatusType.Rejected, Reason: reason);
    }

    public static SendResult RateLimited(string reason, TimeSpan? retryAfter = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        TimeSpan? delay = retryAfter is { } value && value > TimeSpan.Zero ? value : null;
        return new(SendStatusType.RateLimited, Reason: reason, RetryAfter: delay);
    }

    public static SendResult Disconnected(string reason) {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(SendStatusType.Disconnected, Reason: reason);
    }

    public static SendResult TransientFailure(string reason) {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(SendStatusType.TransientFailure, Reason: reason);
    }

    public static SendResult Unknown(string reason) {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(SendStatusType.Unknown, Reason: reason);
    }
}
