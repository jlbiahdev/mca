using Microsoft.Extensions.DependencyInjection;
using Styx.Domain.Interfaces.Services;
using Styx.Infrastructure.XGridCatalog.Catalog;
using Styx.Infrastructure.XGridCatalog.Deployment;
using Styx.Infrastructure.XGridCatalog.Interfaces;
using Styx.Infrastructure.XGridCatalog.Packages;
using Styx.Infrastructure.XGridCatalog.Publishing;

namespace Styx.Infrastructure.XGridCatalog;

public static class XCatServiceCollectionExtensions
{
    /// <summary>
    /// T3 — Catalogue, construction des packages et publication. Dans le Program.cs du runner :
    /// <code>
    /// var xcatOptions = configuration.GetSection("XCat").Get&lt;XCatOptions&gt;() ?? new XCatOptions();
    /// services.AddXCat(connectionString, xcatOptions);
    /// </code>
    /// IFileManager doit être enregistré dans le conteneur (implémentation existante de Styx).
    /// Sans déployeur enregistré (T3), PublishAsync enregistre le catalogue et la traçabilité sans rien déployer.
    /// </summary>
    public static IServiceCollection AddXCat(this IServiceCollection services, string connectionString, XCatOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<IPackageCatalog>(new PackageCatalogRepository(connectionString));
        services.AddSingleton(sp => new RunPackagesFactory(sp.GetRequiredService<IFileManager>()));
        services.AddSingleton<PackagePublisher>();
        return services;
    }

    /// <summary>
    /// T4 — Déploiement sur Azure via l'API XGrid.
    /// <paramref name="authHandler"/> : gestionnaire HTTP authentifié construit par l'appelant
    /// (SgConnectAuthHandler de XGrid-Client, mêmes paramètres SgConnect que XGridContext).
    /// T5 ajoutera ici le déployeur Symphony.
    /// </summary>
    public static IServiceCollection AddXGridPackageDeployer(this IServiceCollection services, HttpMessageHandler authHandler, XCatOptions options)
    {
        var httpClient = new HttpClient(authHandler)
        {
            Timeout = TimeSpan.FromSeconds(options.XGrid.TimeoutSeconds)
        };

        services.AddSingleton<IPackageDeployer>(sp =>
            new XGridPackageDeployer(httpClient, sp.GetRequiredService<IFileManager>(), options));
        return services;
    }
}
