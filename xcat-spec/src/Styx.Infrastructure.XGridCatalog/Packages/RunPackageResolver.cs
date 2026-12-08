using System.IO.Abstractions;
using System.Xml;
using System.Xml.Linq;

namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>
/// T1 — Identifie les deux packages d'un run (modèle et agrégateur) :
/// nom, chemin du zip et empreinte. Ne fait ni appel réseau ni accès base.
/// </summary>
public sealed class RunPackageResolver
{
    private const string ModelZipRelativePath = @"OmenLaunch\bin\publish\omenmodel.zip";
    private const string ConfigFileName = "config.xml";
    private const string AggregatorPathElement = "aggregatorPath";
    private const string AggregatorZipFileName = "aggregator.zip";

    private readonly IFileSystem _fileSystem;
    private readonly string _aggregatorRootPath;

    public RunPackageResolver(IFileSystem fileSystem, XCatOptions options)
    {
        _fileSystem = fileSystem;
        _aggregatorRootPath = options.AggregatorRootPath;
    }

    /// <param name="jobType">Type de job Styx (ex. "Omen savings").</param>
    /// <param name="modelFolder">Dossier modèle sélectionné : celui qui contient OmenLaunch.</param>
    public RunPackages Resolve(string jobType, string modelFolder)
    {
        PackageDefinition model = ResolveModel(jobType, modelFolder);
        PackageDefinition aggregator = ResolveAggregator(modelFolder);
        return new RunPackages(model, aggregator);
    }

    private PackageDefinition ResolveModel(string jobType, string modelFolder)
    {
        string activity = JobActivity.For(jobType);
        string folderName = _fileSystem.Path.GetFileName(modelFolder.TrimEnd('\\', '/'));
        string zipPath = _fileSystem.Path.Combine(modelFolder, ToLocalSeparators(ModelZipRelativePath));

        EnsureFileExists(zipPath, "Package modèle introuvable");

        return new PackageDefinition(
            Name: $"{activity}_{folderName}",
            Type: PackageType.Model,
            ZipPath: zipPath,
            Hash: ComputeHash(zipPath));
    }

    private PackageDefinition ResolveAggregator(string modelFolder)
    {
        string aggregatorExePath = ReadAggregatorPath(modelFolder);

        // Le chemin vient d'un fichier de configuration Windows : on le découpe nous-mêmes
        // pour ne pas dépendre du système d'exploitation qui exécute le code.
        int lastSeparator = aggregatorExePath.LastIndexOfAny(['\\', '/']);
        if (lastSeparator <= 0)
        {
            throw new PackageException($"Chemin d'agrégateur invalide dans {ConfigFileName} : '{aggregatorExePath}'.");
        }

        string aggregatorFolder = aggregatorExePath[..lastSeparator];
        char separator = aggregatorExePath[lastSeparator];
        string zipPath = aggregatorFolder + separator + AggregatorZipFileName;

        EnsureFileExists(zipPath, "Package agrégateur introuvable");

        return new PackageDefinition(
            Name: BuildAggregatorName(aggregatorFolder),
            Type: PackageType.Aggregator,
            ZipPath: zipPath,
            Hash: ComputeHash(zipPath));
    }

    private string ReadAggregatorPath(string modelFolder)
    {
        string configPath = _fileSystem.Path.Combine(modelFolder, ConfigFileName);
        EnsureFileExists(configPath, "Fichier de configuration du modèle introuvable");

        XDocument config;
        try
        {
            config = XDocument.Parse(_fileSystem.File.ReadAllText(configPath));
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            throw new PackageException($"Fichier de configuration du modèle illisible : {configPath}.", ex);
        }

        string? aggregatorPath = config.Descendants(AggregatorPathElement).FirstOrDefault()?.Value.Trim();
        if (string.IsNullOrEmpty(aggregatorPath))
        {
            throw new PackageException($"Entrée {AggregatorPathElement} absente ou vide dans {configPath}.");
        }

        return aggregatorPath;
    }

    /// <summary>
    /// \\serveur\...\Omen_aggregator\dotnetcore8.0\v3.0.0 donne aggregator_dotnetcore8.0_v3.0.0
    /// quand la racine configurée est \\serveur\...\Omen_aggregator.
    /// </summary>
    private string BuildAggregatorName(string aggregatorFolder)
    {
        string root = _aggregatorRootPath.TrimEnd('\\', '/');
        bool isUnderRoot = root.Length > 0
            && aggregatorFolder.Length > root.Length
            && aggregatorFolder.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && aggregatorFolder[root.Length] is '\\' or '/';

        if (!isUnderRoot)
        {
            throw new PackageException(
                $"Le chemin de l'agrégateur '{aggregatorFolder}' n'est pas sous la racine configurée '{_aggregatorRootPath}'.");
        }

        string relativePart = aggregatorFolder[(root.Length + 1)..].Trim('\\', '/');
        return "aggregator_" + relativePart.Replace('\\', '_').Replace('/', '_');
    }

    private void EnsureFileExists(string path, string message)
    {
        if (!_fileSystem.File.Exists(path))
        {
            throw new PackageException($"{message} : {path}.");
        }
    }

    private string ComputeHash(string zipPath)
    {
        try
        {
            using Stream stream = _fileSystem.File.OpenRead(zipPath);
            return PackageHash.Compute(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PackageException($"Impossible de lire le package : {zipPath}.", ex);
        }
    }

    private string ToLocalSeparators(string relativePath)
    {
        return relativePath.Replace('\\', _fileSystem.Path.DirectorySeparatorChar);
    }
}
