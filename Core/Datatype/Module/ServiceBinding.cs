using Microsoft.Extensions.DependencyInjection;

namespace RumDice.Core;

public sealed record ServiceBinding(
    Type ImplementationType,
    ServiceLifetime Lifetime);
