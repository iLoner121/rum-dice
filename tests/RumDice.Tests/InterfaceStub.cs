using System.Reflection;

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
