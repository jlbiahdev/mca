using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Interfaces;

/// <summary>Accès au catalogue des packages (tables package_catalog et package_deployment).</summary>
public interface IPackageCatalog
{
    /// <summary>
    /// Sécurité contre deux soumissions simultanées du même package :
    /// verrou PostgreSQL par nom, libéré quand l'objet retourné est disposé.
    /// </summary>
    Task<IAsyncDisposable> LockPackageNameAsync(string packageName, CancellationToken cancellationToken);

    /// <summary>Enregistre le binaire s'il est inconnu et retourne son id.</summary>
    Task<long> GetOrCreatePackageIdAsync(PackageDefinition package, CancellationToken cancellationToken);

    /// <summary>Ce binaire (nom + empreinte) a-t-il déjà été déployé sur cette plateforme ?</summary>
    Task<bool> IsDeployedAsync(long packageId, string platform, CancellationToken cancellationToken);

    /// <summary>Un package de ce nom, quelle que soit son empreinte, a-t-il déjà été déployé sur cette plateforme ?</summary>
    Task<bool> IsNameDeployedAsync(string packageName, string platform, CancellationToken cancellationToken);

    Task AddDeploymentAsync(long packageId, string platform, CancellationToken cancellationToken);

    Task SetModelJobPackagesAsync(long modelJobId, long modelPackageId, long aggregatorPackageId, CancellationToken cancellationToken);
}
