namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>
/// Un package à déployer : son nom (qui sert aussi de SessionType), son type,
/// le chemin de son zip et l'empreinte SHA256 de ce zip.
/// </summary>
public sealed record PackageDefinition(
    string Name,
    PackageType Type,
    string ZipPath,
    string Hash)
{
    // Décision validée : le SessionType est identique au nom du package.
    public string SessionType => Name;
}
