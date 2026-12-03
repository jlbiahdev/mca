using Styx.XCat.Packages;

namespace Styx.XCat.Deployment;

/// <summary>Déploie un package sur une plateforme (XGrid aujourd'hui, Symphony avec T3).</summary>
public interface IPackageDeployer
{
    /// <summary>Nom de la plateforme, enregistré dans package_deployment.platform.</summary>
    string Platform { get; }

    /// <param name="isFirstDeploymentOfName">
    /// Vrai si aucun package de ce nom n'a encore été déployé sur cette plateforme
    /// (XGrid : il faut alors rattacher le package à son SessionType).
    /// </param>
    Task DeployAsync(PackageDefinition package, bool isFirstDeploymentOfName, CancellationToken cancellationToken);
}
