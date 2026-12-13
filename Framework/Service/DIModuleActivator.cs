using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

public sealed class DIModuleActivator : IModuleActivator {
    public static DIModuleActivator Default { get; } = new();

    public object Resolve(IServiceProvider scopedProvider, Type serviceType) =>
        scopedProvider.GetRequiredService(serviceType);
}
