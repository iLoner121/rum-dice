using Microsoft.Extensions.DependencyInjection;
using RumDice.Framework;

namespace RumDice.Tests.First;

[RumModule(ServiceLifetime.Singleton)]
public sealed class SameName : ModuleScannerTests.IExtension, IDisposable {
    internal static int Constructions;
    public bool IsDisposed { get; private set; }
    public SameName() => Interlocked.Increment(ref Constructions);
    public void Dispose() => IsDisposed = true;
}
