namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>Erreur lors de l'identification d'un package (fichier absent, configuration invalide...).</summary>
public sealed class PackageException : Exception
{
    public PackageException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
