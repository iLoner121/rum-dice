using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Framework;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RumModuleAttribute(ServiceLifetime lifetime = ServiceLifetime.Transient) : Attribute {
    public ServiceLifetime Lifetime { get; } = lifetime;
}
