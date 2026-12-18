namespace RumDice.Framework;

public sealed record Sender {
    public string Id { get; }
    public string Name { get; }

    public Sender(string id, string? name) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Name = name ?? string.Empty;
    }
}
