using Styx.Domain.Interfaces.Services;

namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>
/// T3 — Construit les deux packages d'un run à partir des paramètres techniques du job (lus en base, TS3) :
/// le nom vient du SessionType déjà calculé par l'API, l'empreinte est calculée ici, juste avant le déploiement.
/// </summary>
public sealed class RunPackagesFactory
{
    private readonly IFileManager _fileManager;

    public RunPackagesFactory(IFileManager fileManager)
    {
        _fileManager = fileManager;
    }

    public RunPackages Create(string modelSessionType, string modelZip, string aggSessionType, string aggZip)
    {
        return new RunPackages(
            Model: CreatePackage(modelSessionType, PackageType.Model, modelZip),
            Aggregator: CreatePackage(aggSessionType, PackageType.Aggregator, aggZip));
    }

    private PackageDefinition CreatePackage(string sessionType, PackageType type, string zipPath)
    {
        if (string.IsNullOrWhiteSpace(sessionType))
            throw new ArgumentException($"SessionType du package {type} manquant.", nameof(sessionType));

        if (string.IsNullOrWhiteSpace(zipPath))
            throw new ArgumentException($"Chemin du zip du package {type} manquant.", nameof(zipPath));

        if (!_fileManager.FileExists(zipPath))
            throw new FileNotFoundException($"Package {type} introuvable.", zipPath);

        using Stream content = _fileManager.OpenRead(zipPath);
        return new PackageDefinition(sessionType, type, zipPath, PackageHash.Compute(content));
    }
}
