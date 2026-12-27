using Cove.Connectors.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Connectors;

public static class ConnectorRegistration
{
    /// <summary>Registers every adapter compiled into COVE. Adapters are code in this assembly; nothing is loaded from uploads.</summary>
    public static IServiceCollection AddCoveConnectors(this IServiceCollection services)
    {
        var adapterTypes = typeof(ConnectorRegistration).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(ISourceAdapter).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null);
        foreach (var type in adapterTypes) services.AddSingleton(typeof(ISourceAdapter), type);
        services.AddSingleton<IAdapterRegistry, AdapterRegistry>();
        return services;
    }
}
