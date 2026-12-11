namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>Les deux packages nécessaires à un run.</summary>
public sealed record RunPackages(PackageDefinition Model, PackageDefinition Aggregator);
