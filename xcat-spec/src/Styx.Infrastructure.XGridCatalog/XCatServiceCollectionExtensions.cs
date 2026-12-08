using Styx.Infrastructure.XGridCatalog.Interfaces;
using System.IO.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Styx.Infrastructure.XGridCatalog.Catalog;
using Styx.Infrastructure.XGridCatalog.Deployment;
using Styx.Infrastructure.XGridCatalog.Packages;
using Styx.Infrastructure.XGridCatalog.Publishing;

namespace Styx.Infrastructure.XGridCatalog;

public static class XCatServiceCollectionExtensions
{
    /// <summary>
    /// Enregistrement dans Program.cs, dans le même style que les repositories Styx :
    /// <code>
    /// var xcatOptions = builder.Configuration.GetSection("XCat").Get&lt;XCatOptions&gt;()!;
    /// builder.Services.AddXCat(connStr, xcatOptions);
    /// </code>
    /// </summary>
    public static IServiceCollection AddXCat(this IServiceCollection services, string connectionString, XCatOptions options)
    {
        IFileSystem fileSystem = new FileSystem();

        // HttpClient unique, connexions renouvelées toutes les 5 minutes (changements DNS).
        var httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(options.XGrid.TimeoutSeconds)
        };

        services.AddSingleton(options);
        services.AddSingleton(new RunPackageResolver(fileSystem, options));
        services.AddSingleton<IPackageCatalog>(new PackageCatalogRepository(connectionString));

        // Plateformes actives. T3 ajoutera ici le déployeur Symphony.
        services.AddSingleton<IPackageDeployer>(new XGridPackageDeployer(httpClient, fileSystem, options));

        services.AddSingleton<PackagePublisher>();
        return services;
    }
}
