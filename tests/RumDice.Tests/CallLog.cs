namespace RumDice.Tests;

public sealed class CallLog {
    public List<string> Calls { get; } = [];
    public int Disposed { get; set; }
}
