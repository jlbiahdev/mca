using Dapper;
using Styx.Application.HpcLite.Domain.Factories;
using Styx.Common.Exceptions;

namespace Styx.Application.HpcLite.Domain.Repositories;

public class ModelJobStateRepository(SqlConnectionFactory connectionFactory)
{
    public async Task ClearRunnerAsync(long modelJobId)
    {
        try
        {
            await using var conn = connectionFactory.CreateConnection();
            await conn.ExecuteAsync("UPDATE model_job SET runner_id=NULL WHERE id=@modelJobId", new { modelJobId });
        }
        catch (Exception x)
        {
            throw new DatabaseException(x);
        }
    }

    public async Task FailDataJobsAsync(long modelJobId)
    {
        try
        {
            await using var conn = connectionFactory.CreateConnection();
            await conn.ExecuteAsync(
                @"UPDATE data_job SET state='Failed', change_date_time=NOW()
                  WHERE parent_model_id=@modelJobId
                  AND state NOT IN ('Finished','Failed','Canceled')",
                new { modelJobId });
        }
        catch (Exception x)
        {
            throw new DatabaseException(x);
        }
    }

    public async Task RequeueRunningDataJobsAsync(long modelJobId)
    {
        try
        {
            await using var conn = connectionFactory.CreateConnection();
            await conn.ExecuteAsync(
                @"UPDATE data_job SET state='Queued', change_date_time=NOW()
                  WHERE parent_model_id=@modelJobId
                  AND state='Running'",
                new { modelJobId });
        }
        catch (Exception x)
        {
            throw new DatabaseException(x);
        }
    }
}
