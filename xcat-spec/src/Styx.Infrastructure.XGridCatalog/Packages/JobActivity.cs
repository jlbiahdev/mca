namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>
/// Activité utilisée comme préfixe du nom du package modèle.
/// À adapter : le type de job doit venir de sa représentation existante dans Styx,
/// pas d'un libellé affiché à l'écran.
/// </summary>
public static class JobActivity
{
    private static readonly Dictionary<string, string> ActivityByJobType =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Omen savings"] = "savings",
            ["Omen non life"] = "nonlife",
            ["Omen risk life"] = "risklife",
            ["Omen tdr"] = "tdr",
            ["Omen risk life kp"] = "risklife_kp",
            ["Omen savings brd"] = "savings_brd",
        };

    public static string For(string jobType)
    {
        if (ActivityByJobType.TryGetValue(jobType, out var activity))
        {
            return activity;
        }

        throw new PackageException($"Type de job non supporté pour le déploiement des binaires : '{jobType}'.");
    }
}
