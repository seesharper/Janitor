using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Janitor;

/// <summary>
/// Extension methods for registering the janitor with an <see cref="IServiceCollection"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IJanitor"/> as a singleton.
    /// </summary>
    /// <remarks>
    /// The janitor uses the <see cref="TimeProvider"/> registered in the container, or <see cref="TimeProvider.System"/>
    /// if there is none. The janitor doesn't run any tasks until <see cref="IJanitor.Start(CancellationToken)"/> is called,
    /// typically from a hosted service.
    /// </remarks>
    /// <param name="services">The <see cref="IServiceCollection"/> to add the janitor to.</param>
    /// <param name="config">An optional callback, invoked when the janitor is first resolved, used to schedule tasks.</param>
    /// <returns>The <see cref="IServiceCollection"/>, for chaining.</returns>
    public static IServiceCollection AddJanitor(this IServiceCollection services, Action<IServiceProvider, IJanitor>? config = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IJanitor>(sp =>
        {
            var janitor = new DefaultJanitor(
                sp,
                sp.GetService<ILogger<DefaultJanitor>>() ?? NullLogger<DefaultJanitor>.Instance,
                sp.GetService<TimeProvider>() ?? TimeProvider.System);
            config?.Invoke(sp, janitor);
            return janitor;
        });

        return services;
    }
}
