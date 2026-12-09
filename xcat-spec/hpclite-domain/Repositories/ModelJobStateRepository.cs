using Dapper;
using Styx.Application.HpcLite.Domain.Factories;
using Styx.Common.Exceptions;

namespace Styx.Application.HpcLite.Domain.Repositories;

/// <summary>
/// BUG — Requêtes d'état du model_job communes au scheduler et au runner.
/// Remplace les copies de FailDataJobsAsync et ClearRunnerAsync
/// (ModelJobRepository du scheduler, JobRepository du runner).
/// Placé dans HpcLite.Domain, à côté de SqlConnectionFactory ; à déplacer avec le ticket REFACTO.
/// </summary>
public class ModelJobStateRepository(SqlConnectionFactory connectionFactory)
{
    /// <summary>Passe à Failed les data_job non terminés d'un model_job.</summary>
    public async Task FailDataJobsAsync(long modelJobId)
    {
        try
        {
            await using var conn = connectionFactory.CreateConnection();
            await conn.ExecuteAsync(
                @"UPDATE public.data_job SET state='Failed', change_date_time=NOW()
                  WHERE parent_model_id=@modelJobId
                  AND state NOT IN ('Finished','Failed','Canceled')",
                new { modelJobId });
        }
        catch (Exception x)
        {
            throw new DatabaseException(x);
        }
    }

    /// <summary>Détache le runner du model_job.</summary>
    public async Task ClearRunnerAsync(long modelJobId)
    {
        try
        {
            await using var conn = connectionFactory.CreateConnection();
            await conn.ExecuteAsync(
                "UPDATE public.model_job SET runner_id=NULL WHERE id=@modelJobId",
                new { modelJobId });
        }
        catch (Exception x)
        {
            throw new DatabaseException(x);
        }
    }
}
