namespace Styx.Infrastructure.XGridCatalog.Deployment;

/// <summary>Échec du déploiement d'un package sur une plateforme.</summary>
public sealed class PackageDeploymentException : Exception
{
    public PackageDeploymentException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
