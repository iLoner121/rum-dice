using System.Reflection;
using RumDice.Framework;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RumDice.Core;

public static class ModuleServiceCollectionExtensions {
    public static IServiceCollection AddRumModules(this IServiceCollection services,
        IEnumerable<Assembly> assemblies, IEnumerable<Type>? spiTypes = null, string sourceId = "builtin") {
        var scan = ModuleScanner.Scan(sourceId, assemblies, spiTypes);
        var invalid = scan.ServiceTable.FirstOrDefault(b => !Enum.IsDefined(b.Lifetime));
        if (invalid is not null)
            throw new InvalidOperationException($"{invalid.ImplementationType.FullName} 的服务生命周期无效");

        foreach (var binding in scan.ServiceTable)
            services.TryAdd(new ServiceDescriptor(binding.ImplementationType, binding.ImplementationType, binding.Lifetime));
        if (scan.SpiTable.Count != 0) {
            var lifetimeTable = scan.ServiceTable.ToDictionary(b => b.ImplementationType, b => b.Lifetime);
            foreach (var spi in scan.SpiTable) {
                var lifetime = lifetimeTable.GetValueOrDefault(spi.ImplementationType, ServiceLifetime.Singleton);
                services.TryAddEnumerable(new ServiceDescriptor(spi.ContractType, spi.ImplementationType, lifetime));
            }
        }

        services.ValidateReplyProviders();
        services.AddSingleton(scan.Bundle);
        services.AddSingleton(scan.Stats);
        return services;
    }

    internal static void ValidateReplyProviders(this IServiceCollection services) {
        foreach (var service in services) {
            if (typeof(IReplyOverrideProvider).IsAssignableFrom(service.ServiceType) &&
                service.Lifetime != ServiceLifetime.Singleton)
                throw new InvalidOperationException("回复词覆盖提供者必须为单例");
        }
    }
}
