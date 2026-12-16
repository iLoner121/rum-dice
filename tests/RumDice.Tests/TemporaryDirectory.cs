namespace RumDice.Tests;

public sealed class TemporaryDirectory : IDisposable {
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "rumdice-tests-" + Guid.NewGuid().ToString("N"));
    public TemporaryDirectory() => Directory.CreateDirectory(Root);
    public void Dispose() => Directory.Delete(Root, recursive: true);
}
