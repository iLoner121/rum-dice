namespace RumDice.Framework;

public sealed record MessageReference {
    public string Id { get; }
    public Sender? Sender { get; init; }
    public string? Text { get; init; }

    public MessageReference(string id) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }
}
