using System.IO.Abstractions.TestingHelpers;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Tests;

[TestFixture]
public sealed class RunPackageResolverTests
{
    // Chemins au format Windows, comme en production : ces tests s'exécutent sous Windows.
    private const string ModelFolder = @"C:\models\2026.04.01_init";
    private const string ModelZip = @"C:\models\2026.04.01_init\OmenLaunch\bin\publish\omenmodel.zip";
    private const string ConfigPath = @"C:\models\2026.04.01_init\config.xml";
    private const string AggregatorRoot = @"\\server\hpc\Omen\Omen_aggregator";
    private const string AggregatorExe = @"\\server\hpc\Omen\Omen_aggregator\dotnetcore8.0\v3.0.0\OmenAggregatorLaunch.exe";
    private const string AggregatorZip = @"\\server\hpc\Omen\Omen_aggregator\dotnetcore8.0\v3.0.0\aggregator.zip";

    private MockFileSystem _fileSystem = null!;

    [SetUp]
    public void SetUp()
    {
        _fileSystem = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [ModelZip] = new("model binary"),
            [ConfigPath] = new(ConfigWithAggregatorPath(AggregatorExe)),
            [AggregatorZip] = new("aggregator binary"),
        });
    }

    [TestCase("Omen savings", "savings_2026.04.01_init")]
    [TestCase("Omen non life", "nonlife_2026.04.01_init")]
    [TestCase("Omen risk life", "risklife_2026.04.01_init")]
    [TestCase("Omen tdr", "tdr_2026.04.01_init")]
    [TestCase("Omen risk life kp", "risklife_kp_2026.04.01_init")]
    [TestCase("Omen savings brd", "savings_brd_2026.04.01_init")]
    public void Model_package_name_is_activity_then_model_folder_name(string jobType, string expectedName)
    {
        RunPackages packages = CreateResolver().Resolve(jobType, ModelFolder);

        Assert.That(packages.Model.Name, Is.EqualTo(expectedName));
    }

    [Test]
    public void Model_package_points_to_omenmodel_zip_and_has_its_hash()
    {
        RunPackages packages = CreateResolver().Resolve("Omen savings", ModelFolder);

        Assert.Multiple(() =>
        {
            Assert.That(packages.Model.Type, Is.EqualTo(PackageType.Model));
            Assert.That(packages.Model.ZipPath, Is.EqualTo(ModelZip));
            Assert.That(packages.Model.SessionType, Is.EqualTo(packages.Model.Name));
            Assert.That(packages.Model.Hash, Has.Length.EqualTo(64));
        });
    }

    [Test]
    public void Aggregator_package_name_comes_from_the_path_below_the_root()
    {
        RunPackages packages = CreateResolver().Resolve("Omen savings", ModelFolder);

        Assert.Multiple(() =>
        {
            Assert.That(packages.Aggregator.Name, Is.EqualTo("aggregator_dotnetcore8.0_v3.0.0"));
            Assert.That(packages.Aggregator.Type, Is.EqualTo(PackageType.Aggregator));
            Assert.That(packages.Aggregator.ZipPath, Is.EqualTo(AggregatorZip));
        });
    }

    [Test]
    public void Aggregator_root_comparison_ignores_case()
    {
        var resolver = CreateResolver(aggregatorRoot: AggregatorRoot.ToUpperInvariant() + @"\");

        RunPackages packages = resolver.Resolve("Omen savings", ModelFolder);

        Assert.That(packages.Aggregator.Name, Is.EqualTo("aggregator_dotnetcore8.0_v3.0.0"));
    }

    [Test]
    public void Model_and_aggregator_with_different_content_have_different_hashes()
    {
        RunPackages packages = CreateResolver().Resolve("Omen savings", ModelFolder);

        Assert.That(packages.Model.Hash, Is.Not.EqualTo(packages.Aggregator.Hash));
    }

    [Test]
    public void Unknown_job_type_is_rejected()
    {
        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("UFX", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("UFX"));
    }

    [Test]
    public void Missing_model_zip_is_rejected()
    {
        _fileSystem.RemoveFile(ModelZip);

        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("omenmodel.zip"));
    }

    [Test]
    public void Missing_config_xml_is_rejected()
    {
        _fileSystem.RemoveFile(ConfigPath);

        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("config.xml"));
    }

    [Test]
    public void Unreadable_config_xml_is_rejected()
    {
        ReplaceFile(ConfigPath, new MockFileData("<config><aggregatorPath>"));

        Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));
    }

    [Test]
    public void Missing_aggregator_path_is_rejected()
    {
        ReplaceFile(ConfigPath, new MockFileData("<config></config>"));

        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("aggregatorPath"));
    }

    [Test]
    public void Empty_aggregator_path_is_rejected()
    {
        ReplaceFile(ConfigPath, new MockFileData(ConfigWithAggregatorPath("  ")));

        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("aggregatorPath"));
    }

    [Test]
    public void Aggregator_path_outside_the_root_is_rejected()
    {
        const string otherExe = @"\\other\share\v3.0.0\OmenAggregatorLaunch.exe";
        ReplaceFile(ConfigPath, new MockFileData(ConfigWithAggregatorPath(otherExe)));
        _fileSystem.AddFile(@"\\other\share\v3.0.0\aggregator.zip", new MockFileData("x"));

        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("racine"));
    }

    [Test]
    public void Missing_aggregator_zip_is_rejected()
    {
        _fileSystem.RemoveFile(AggregatorZip);

        var ex = Assert.Throws<PackageException>(() => CreateResolver().Resolve("Omen savings", ModelFolder));

        Assert.That(ex!.Message, Does.Contain("aggregator.zip"));
    }

    private void ReplaceFile(string path, MockFileData data)
    {
        _fileSystem.RemoveFile(path);
        _fileSystem.AddFile(path, data);
    }

    private RunPackageResolver CreateResolver(string aggregatorRoot = AggregatorRoot)
    {
        return new RunPackageResolver(_fileSystem, new XCatOptions { AggregatorRootPath = aggregatorRoot });
    }

    private static string ConfigWithAggregatorPath(string aggregatorPath)
    {
        return $"<config><aggregatorPath>{aggregatorPath}</aggregatorPath></config>";
    }
}
