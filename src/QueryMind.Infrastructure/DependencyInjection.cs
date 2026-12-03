using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace QueryMind.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers infrastructure configuration; database adapters are added in Phase 2.</summary>
    public static IServiceCollection AddQueryMindInfrastructure(this IServiceCollection services, Action<DatabaseOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        OptionsBuilder<DatabaseOptions> options = services.AddOptions<DatabaseOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.Validate(o => o.Validate().Count == 0, "Invalid QueryMind database configuration.");
        return services;
    }
}
