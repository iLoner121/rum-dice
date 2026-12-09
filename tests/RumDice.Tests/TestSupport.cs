using System.Reflection;
using RumDice.Framework;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace RumDice.Tests;

// Strict, test-only interface replacement. Unexpected calls fail immediately.
public class InterfaceStub : DispatchProxy {
    public Func<MethodInfo, object?[]?, object?> Call { get; set; } =
        (method, _) => throw new InvalidOperationException($"Unexpected call: {method.Name}");
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    public static T Create<T>(Func<MethodInfo, object?[]?, object?> call) where T : class {
        var value = DispatchProxy.Create<T, InterfaceStub>();
        ((InterfaceStub)(object)value).Call = call;
        return value;
    }
}

public sealed class ManualClock {
    public DateTimeOffset UtcNow { get; private set; } = DateTimeOffset.UnixEpoch;
    public void Advance(TimeSpan elapsed) {
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        UtcNow += elapsed;
    }
}

public sealed class RecordingSender {
    public List<(string Text, Post Context)> Sent { get; } = new();
    public Exception? Failure { get; set; }
    public IClientCPanel Client => InterfaceStub.Create<IClientCPanel>((method, args) => {
        if (method.Name != nameof(IClientCPanel.SendMsgAsync) || args![0] is not string text)
            throw new InvalidOperationException($"Unexpected send overload: {method}");
        if (Failure is not null) return new ValueTask(Task.FromException(Failure));
        Sent.Add((text, (Post)args[1]!));
        return ValueTask.CompletedTask;
    });
}

public sealed class TemporaryDirectory : IDisposable {
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "rumdice-tests-" + Guid.NewGuid().ToString("N"));
    public TemporaryDirectory() => Directory.CreateDirectory(Root);
    public void Dispose() => Directory.Delete(Root, recursive: true);
}
