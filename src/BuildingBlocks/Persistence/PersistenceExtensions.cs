using FSH.Framework.Persistence.Inteceptors;
using FSH.Framework.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FSH.Framework.Persistence;

/// <summary>
/// Extension methods for configuring persistence services and database contexts.
/// </summary>
public static class PersistenceExtensions
{
    /// <summary>
    /// Adds database configuration options to the service collection with validation.
    /// </summary>
    /// <param name="services">The service collection to add options to.</param>
    /// <param name="configuration">The configuration instance containing database settings.</param>
    /// <returns>The service collection for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when configuration is null.</exception>
    public static IServiceCollection AddHeroDatabaseOptions(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(nameof(DatabaseOptions)))
            .ValidateDataAnnotations()
            .Validate(o => !string.IsNullOrWhiteSpace(o.Provider), "DatabaseOptions.Provider is required.")
            .ValidateOnStart();
        services.AddHostedService<DatabaseOptionsStartupLogger>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ISaveChangesInterceptor, AuditableEntitySaveChangesInterceptor>();
        services.AddScoped<ISaveChangesInterceptor, DomainEventsInterceptor>();
        services.TryAddScoped<IScopedDbConnectionProvider, ScopedDbConnectionProvider>();
        services.TryAddScoped<AmbientDbTransactionRegistry>();
        return services;
    }

    /// <summary>
    /// Adds a configured Entity Framework DbContext to the service collection.
    /// </summary>
    /// <typeparam name="TContext">The type of the DbContext to configure.</typeparam>
    /// <param name="services">The service collection to add the context to.</param>
    /// <param name="migrationsAssembly">
    /// The assembly holding this context's migrations. When null or empty, the value falls back to
    /// <see cref="DatabaseOptions.MigrationsAssembly"/>, so a context that does not pin its own
    /// migrations assembly behaves exactly as before.
    /// </param>
    /// <returns>The service collection for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when services is null.</exception>
    public static IServiceCollection AddHeroDbContext<TContext>(this IServiceCollection services, string? migrationsAssembly = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddDbContext<TContext>((sp, options) =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            var dbConfig = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;

            // Every context in the scope gets the same DbConnection object, so a write on one can
            // join a transaction opened on another (see IScopedDbConnectionProvider).
            var connection = sp.GetRequiredService<IScopedDbConnectionProvider>()
                .GetConnection(dbConfig.Provider, dbConfig.ConnectionString);

            // A context that pins its own migrations assembly wins; otherwise the global
            // DatabaseOptions value keeps governing every context (the historical behaviour).
            string effectiveMigrationsAssembly = migrationsAssembly is not null && migrationsAssembly.Length > 0
                ? migrationsAssembly
                : dbConfig.MigrationsAssembly;

            options.ConfigureHeroDatabase(dbConfig.Provider, connection, effectiveMigrationsAssembly, env.IsDevelopment());
            options.AddInterceptors(sp.GetServices<ISaveChangesInterceptor>());
            options.AddInterceptors(sp.GetRequiredService<AmbientDbTransactionRegistry>());
        });
        return services;
    }
}