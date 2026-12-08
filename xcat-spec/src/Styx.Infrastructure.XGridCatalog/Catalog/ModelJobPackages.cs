namespace Styx.Infrastructure.XGridCatalog.Catalog;

/// <summary>Packages utilisés par un run, pour la traçabilité.</summary>
public sealed class ModelJobPackages
{
    public long ModelJobId { get; set; }
    public string? ModelPackageName { get; set; }
    public string? ModelPackageHash { get; set; }
    public string? AggregatorPackageName { get; set; }
    public string? AggregatorPackageHash { get; set; }
}
