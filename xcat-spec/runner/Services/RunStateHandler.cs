namespace Styx.Application.HpcLite.Runner.Services;

/// <summary>
/// BUG — Mise à jour de l'état du run après une erreur du pipeline (échec ou remise en file).
/// Ne lève jamais : le runner doit toujours pouvoir se désenregistrer ensuite.
/// </summary>
public static class RunStateHandler
{
    public static async Task TryUpdateAsync(Func<Task> updateState, Action<Exception> logError)
    {
        try
        {
            await updateState();
        }
        catch (Exception ex)
        {
            logError(ex);
        }
    }
}
