namespace Styx.Infrastructure.XGridCatalog;

/// <summary>Configuration de la fonctionnalité (section "XCat" de appsettings.json).</summary>
public sealed class XCatOptions
{
    /// <summary>
    /// Active le déploiement des packages avant le storage (T3 : false ; T4 : true).
    /// </summary>
    public bool Enabled { get; set; }

    public XGridOptions XGrid { get; set; } = new();
}

public sealed class XGridOptions
{
    /// <summary>Adresse de l'API XGrid, sans le segment d'environnement.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Segment d'environnement de l'URL, par exemple azure-dev-west.</summary>
    public string Environment { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    /// <summary>Valeur de "services" envoyée au rattachement d'un package modèle (à confirmer avec l'équipe XGrid).</summary>
    public string[] ModelServices { get; set; } = [];

    /// <summary>Valeur de "services" envoyée au rattachement d'un package agrégateur (à confirmer avec l'équipe XGrid).</summary>
    public string[] AggregatorServices { get; set; } = [];

    public int TimeoutSeconds { get; set; } = 600;
}
