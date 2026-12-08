using Styx.Infrastructure.XGridCatalog.Interfaces;
using Dapper;
using Npgsql;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Catalog;

/// <summary>
/// T4 — Catalogue des packages en base PostgreSQL.
/// Même style que les repositories Styx : chaîne de connexion, une connexion par méthode, Dapper.
/// </summary>
public sealed class PackageCatalogRepository : IPackageCatalog
{
    private readonly string _connectionString;

    public PackageCatalogRepository(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<IAsyncDisposable> LockPackageNameAsync(string packageName, CancellationToken cancellationToken)
    {
        // Verrou de session : il vit tant que cette connexion reste ouverte.
        var conn = new NpgsqlConnection(_connectionString);
        try
        {
            await conn.OpenAsync(cancellationToken);
            await conn.ExecuteAsync(new CommandDefinition(
                "SELECT pg_advisory_lock(hashtext(@packageName))",
                new { packageName },
                cancellationToken: cancellationToken));
            return new PackageNameLock(conn, packageName);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    public async Task<long> GetOrCreatePackageIdAsync(PackageDefinition package, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(_connectionString);

        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO package_catalog (package_name, package_type, package_hash, source_path)
              VALUES (@Name, @Type, @Hash, @ZipPath)
              ON CONFLICT (package_name, package_hash) DO NOTHING",
            new { package.Name, Type = package.Type.ToString(), package.Hash, package.ZipPath },
            cancellationToken: cancellationToken));

        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT id FROM package_catalog WHERE package_name = @Name AND package_hash = @Hash",
            new { package.Name, package.Hash },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> IsDeployedAsync(long packageId, string platform, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            @"SELECT EXISTS (SELECT 1 FROM package_deployment
                             WHERE package_id = @packageId AND platform = @platform)",
            new { packageId, platform },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> IsNameDeployedAsync(string packageName, string platform, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            @"SELECT EXISTS (SELECT 1 FROM package_deployment d
                             JOIN package_catalog c ON c.id = d.package_id
                             WHERE c.package_name = @packageName AND d.platform = @platform)",
            new { packageName, platform },
            cancellationToken: cancellationToken));
    }

    public async Task AddDeploymentAsync(long packageId, string platform, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO package_deployment (package_id, platform)
              VALUES (@packageId, @platform)
              ON CONFLICT (package_id, platform) DO NOTHING",
            new { packageId, platform },
            cancellationToken: cancellationToken));
    }

    public async Task SetModelJobPackagesAsync(
        long modelJobId, long modelPackageId, long aggregatorPackageId, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        int updated = await conn.ExecuteAsync(new CommandDefinition(
            @"UPDATE model_job
              SET model_package_id = @modelPackageId,
                  aggregator_package_id = @aggregatorPackageId
              WHERE id = @modelJobId",
            new { modelJobId, modelPackageId, aggregatorPackageId },
            cancellationToken: cancellationToken));

        if (updated == 0)
        {
            throw new InvalidOperationException($"Run introuvable : model_job {modelJobId}.");
        }
    }

    /// <summary>Traçabilité : packages et empreintes utilisés par un run.</summary>
    public async Task<ModelJobPackages?> GetModelJobPackagesAsync(long modelJobId, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        return await conn.QuerySingleOrDefaultAsync<ModelJobPackages>(new CommandDefinition(
            @"SELECT mj.id           AS ModelJobId,
                     mp.package_name AS ModelPackageName,
                     mp.package_hash AS ModelPackageHash,
                     ap.package_name AS AggregatorPackageName,
                     ap.package_hash AS AggregatorPackageHash
              FROM model_job mj
              LEFT JOIN package_catalog mp ON mp.id = mj.model_package_id
              LEFT JOIN package_catalog ap ON ap.id = mj.aggregator_package_id
              WHERE mj.id = @modelJobId",
            new { modelJobId },
            cancellationToken: cancellationToken));
    }

    private sealed class PackageNameLock : IAsyncDisposable
    {
        private readonly NpgsqlConnection _conn;
        private readonly string _packageName;

        public PackageNameLock(NpgsqlConnection conn, string packageName)
        {
            _conn = conn;
            _packageName = packageName;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _conn.ExecuteAsync(
                    "SELECT pg_advisory_unlock(hashtext(@packageName))",
                    new { packageName = _packageName });
            }
            finally
            {
                // Fermer la connexion libère aussi le verrou si l'unlock a échoué.
                await _conn.DisposeAsync();
            }
        }
    }
}
