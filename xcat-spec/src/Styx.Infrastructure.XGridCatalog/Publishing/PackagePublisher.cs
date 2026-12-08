using Styx.Infrastructure.XGridCatalog.Interfaces;
using Styx.Infrastructure.XGridCatalog.Catalog;
using Styx.Infrastructure.XGridCatalog.Deployment;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Publishing;

/// <summary>
/// T4 — Appelé dans le flux de soumission, avant l'envoi du job à XGrid :
/// déploie uniquement ce qui doit l'être, puis rattache au run les packages utilisés.
/// Toute exception doit faire passer le run en échec, sans envoi du job.
/// </summary>
public sealed class PackagePublisher
{
    private readonly IPackageCatalog _catalog;
    private readonly IReadOnlyList<IPackageDeployer> _deployers;

    /// <param name="deployers">Plateformes actives : Azure aujourd'hui, Symphony quand T3 sera livré.</param>
    public PackagePublisher(IPackageCatalog catalog, IEnumerable<IPackageDeployer> deployers)
    {
        _catalog = catalog;
        _deployers = deployers.ToList();
    }

    public async Task PublishAsync(long modelJobId, RunPackages packages, CancellationToken cancellationToken)
    {
        long modelPackageId = await PublishPackageAsync(packages.Model, cancellationToken);
        long aggregatorPackageId = await PublishPackageAsync(packages.Aggregator, cancellationToken);

        await _catalog.SetModelJobPackagesAsync(modelJobId, modelPackageId, aggregatorPackageId, cancellationToken);
    }

    private async Task<long> PublishPackageAsync(PackageDefinition package, CancellationToken cancellationToken)
    {
        // Sécurité : deux soumissions simultanées du même package ne déploient pas en même temps.
        await using IAsyncDisposable packageLock = await _catalog.LockPackageNameAsync(package.Name, cancellationToken);

        long packageId = await _catalog.GetOrCreatePackageIdAsync(package, cancellationToken);

        foreach (IPackageDeployer deployer in _deployers)
        {
            bool alreadyDeployed = await _catalog.IsDeployedAsync(packageId, deployer.Platform, cancellationToken);
            if (alreadyDeployed)
            {
                continue;
            }

            bool isFirstDeploymentOfName = !await _catalog.IsNameDeployedAsync(package.Name, deployer.Platform, cancellationToken);

            await deployer.DeployAsync(package, isFirstDeploymentOfName, cancellationToken);

            // Enregistré seulement après un déploiement réussi.
            await _catalog.AddDeploymentAsync(packageId, deployer.Platform, cancellationToken);
        }

        return packageId;
    }
}
