using Styx.Infrastructure.Factories;
using Dapper;
using Npgsql;
using Styx.Infrastructure.XGridCatalog.Catalog;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.IntegrationTests;

/// <summary>
/// Tests d'intégration sur une base PostgreSQL jetable.
/// Projet lancé à la main (hors build) : chaîne de connexion dans la variable d'environnement XCAT_TEST_DB.
/// La base est vidée avant chaque test : ne jamais pointer sur une base partagée.
/// </summary>
[TestFixture]
public sealed class PackageCatalogRepositoryTests
{
    private string _connectionString = null!;
    private PackageCatalogRepository _repository = null!;

    [OneTimeSetUp]
    public async Task CreateSchema()
    {
        _connectionString = Environment.GetEnvironmentVariable("XCAT_TEST_DB") ?? string.Empty;
        if (string.IsNullOrEmpty(_connectionString))
        {
            Assert.Fail("XCAT_TEST_DB non défini : renseigner la chaîne de connexion d'une base de test jetable.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        // model_job réduit au strict nécessaire pour ces tests.
        await conn.ExecuteAsync("CREATE TABLE IF NOT EXISTS model_job (id BIGINT PRIMARY KEY)");
        await conn.ExecuteAsync(ReadSchemaScript());
    }

    [SetUp]
    public async Task CleanTables()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.ExecuteAsync("TRUNCATE package_deployment, package_catalog, model_job RESTART IDENTITY CASCADE");
        await conn.ExecuteAsync("INSERT INTO model_job (id) VALUES (1001), (1002)");
        _repository = new PackageCatalogRepository(new SqlConnectionFactory(_connectionString));
    }

    [Test]
    public async Task Same_binary_is_recorded_only_once()
    {
        PackageDefinition package = Package("savings_2026.04.01_init", 'a');

        long first = await _repository.GetOrCreatePackageIdAsync(package, CancellationToken.None);
        long second = await _repository.GetOrCreatePackageIdAsync(package, CancellationToken.None);

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public async Task Same_name_with_another_hash_is_a_new_binary()
    {
        long first = await _repository.GetOrCreatePackageIdAsync(Package("savings_2026.04.01_init", 'a'), CancellationToken.None);
        long second = await _repository.GetOrCreatePackageIdAsync(Package("savings_2026.04.01_init", 'b'), CancellationToken.None);

        Assert.That(second, Is.Not.EqualTo(first));
    }

    [Test]
    public async Task Concurrent_recording_of_the_same_binary_returns_one_id()
    {
        PackageDefinition package = Package("savings_2026.04.01_init", 'a');

        long[] ids = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => _repository.GetOrCreatePackageIdAsync(package, CancellationToken.None)));

        Assert.That(ids.Distinct().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task Deployment_is_tracked_per_platform()
    {
        long id = await _repository.GetOrCreatePackageIdAsync(Package("savings_2026.04.01_init", 'a'), CancellationToken.None);

        await _repository.AddDeploymentAsync(id, "Azure", CancellationToken.None);
        await _repository.AddDeploymentAsync(id, "Azure", CancellationToken.None); // sans erreur grâce à ON CONFLICT

        bool onAzure = await _repository.IsDeployedAsync(id, "Azure", CancellationToken.None);
        bool onSymphony = await _repository.IsDeployedAsync(id, "Symphony", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(onAzure, Is.True);
            Assert.That(onSymphony, Is.False);
        });
    }

    [Test]
    public async Task Name_is_known_on_a_platform_once_any_of_its_binaries_is_deployed()
    {
        long oldBinary = await _repository.GetOrCreatePackageIdAsync(Package("savings_2026.04.01_init", 'a'), CancellationToken.None);
        await _repository.AddDeploymentAsync(oldBinary, "Azure", CancellationToken.None);

        bool knownName = await _repository.IsNameDeployedAsync("savings_2026.04.01_init", "Azure", CancellationToken.None);
        bool otherName = await _repository.IsNameDeployedAsync("savings_2026.04.02_init", "Azure", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(knownName, Is.True);
            Assert.That(otherName, Is.False);
        });
    }

    [Test]
    public async Task Run_packages_can_be_read_back()
    {
        long model = await _repository.GetOrCreatePackageIdAsync(Package("savings_2026.04.01_init", 'a'), CancellationToken.None);
        long aggregator = await _repository.GetOrCreatePackageIdAsync(Package("aggregator_dotnetcore8.0_v3.0.0", 'b'), CancellationToken.None);

        await _repository.SetModelJobPackagesAsync(1001, model, aggregator, CancellationToken.None);
        await _repository.SetModelJobPackagesAsync(1002, model, aggregator, CancellationToken.None); // deux runs, mêmes packages
        ModelJobPackages? packages = await _repository.GetModelJobPackagesAsync(1001, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(packages!.ModelPackageName, Is.EqualTo("savings_2026.04.01_init"));
            Assert.That(packages.ModelPackageHash, Is.EqualTo(new string('a', 64)));
            Assert.That(packages.AggregatorPackageName, Is.EqualTo("aggregator_dotnetcore8.0_v3.0.0"));
            Assert.That(packages.AggregatorPackageHash, Is.EqualTo(new string('b', 64)));
        });
    }

    [Test]
    public void Unknown_run_is_rejected()
    {
        Assert.ThrowsAsync<InvalidOperationException>(
            () => _repository.SetModelJobPackagesAsync(9999, 1, 1, CancellationToken.None));
    }

    [Test]
    public void Unknown_package_is_rejected_by_the_foreign_key()
    {
        Assert.ThrowsAsync<PostgresException>(
            () => _repository.SetModelJobPackagesAsync(1001, 9999, 9999, CancellationToken.None));
    }

    [Test]
    public async Task Name_lock_blocks_a_second_holder_until_released()
    {
        await using (await _repository.LockPackageNameAsync("savings_2026.04.01_init", CancellationToken.None))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            Assert.That(
                async () => await _repository.LockPackageNameAsync("savings_2026.04.01_init", timeout.Token),
                Throws.InstanceOf<OperationCanceledException>().Or.InstanceOf<NpgsqlException>());
        }

        // Après libération, le verrou s'obtient de nouveau sans attendre.
        using var secondTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using (await _repository.LockPackageNameAsync("savings_2026.04.01_init", secondTimeout.Token))
        {
        }
    }

    private static PackageDefinition Package(string name, char hashCharacter)
    {
        return new PackageDefinition(name, PackageType.Model, $@"C:\{name}.zip", new string(hashCharacter, 64));
    }

    private static string ReadSchemaScript()
    {
        using Stream stream = typeof(PackageCatalogRepositoryTests).Assembly
            .GetManifestResourceStream("001_xcat_packages.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
