namespace Styx.Application.HpcLite.Runner.Services;

/// <summary>
/// BUG — Met le run en échec après une erreur du pipeline du runner (hors jobs de run).
/// Isolé de Program.cs pour être testable.
/// </summary>
public static class RunFailureHandler
{
    /// <summary>
    /// Appelle <paramref name="failDataJobs"/> ; ne lève jamais, pour que le runner puisse toujours se désenregistrer ensuite.
    /// </summary>
    public static async Task MarkRunFailedAsync(Func<Task> failDataJobs, Action<Exception> logError)
    {
        try
        {
            await failDataJobs();
        }
        catch (Exception ex)
        {
            logError(ex);
        }
    }
}
