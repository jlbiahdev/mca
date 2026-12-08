using System.Text;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Styx.Domain.Interfaces.Services;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Tests;

[TestFixture]
public sealed class RunPackagesFactoryTests
{
    private const string ModelZip = @"\\share\models\2026.04.01_init\OmenLaunch\bin\publish\omenmodel.zip";
    private const string AggZip = @"\\share\Omen_aggregator\dotnetcore8.0\v3.0.0\aggregator.zip";

    private IFileManager _fileManager = null!;
    private RunPackagesFactory _factory = null!;

    [SetUp]
    public void SetUp()
    {
        _fileManager = Substitute.For<IFileManager>();
        _fileManager.FileExists(Arg.Any<string>()).Returns(true);
        _fileManager.OpenRead(ModelZip).Returns(_ => Content("model"));
        _fileManager.OpenRead(AggZip).Returns(_ => Content("aggregator"));
        _factory = new RunPackagesFactory(_fileManager);
    }

    [Test]
    public void Create_uses_the_session_types_as_package_names()
    {
        RunPackages packages = _factory.Create("savings_2026.04.01_init", ModelZip, "aggregator_dotnetcore8.0_v3.0.0", AggZip);

        Assert.Multiple(() =>
        {
            Assert.That(packages.Model.Name, Is.EqualTo("savings_2026.04.01_init"));
            Assert.That(packages.Model.Type, Is.EqualTo(PackageType.Model));
            Assert.That(packages.Model.ZipPath, Is.EqualTo(ModelZip));
            Assert.That(packages.Aggregator.Name, Is.EqualTo("aggregator_dotnetcore8.0_v3.0.0"));
            Assert.That(packages.Aggregator.Type, Is.EqualTo(PackageType.Aggregator));
            Assert.That(packages.Aggregator.ZipPath, Is.EqualTo(AggZip));
        });
    }

    [Test]
    public void Create_computes_the_hash_of_each_zip()
    {
        RunPackages packages = _factory.Create("model", ModelZip, "agg", AggZip);

        Assert.Multiple(() =>
        {
            Assert.That(packages.Model.Hash, Is.EqualTo(PackageHash.Compute(Content("model"))));
            Assert.That(packages.Aggregator.Hash, Is.EqualTo(PackageHash.Compute(Content("aggregator"))));
        });
    }

    [Test]
    public void Create_fails_when_a_zip_is_missing()
    {
        _fileManager.FileExists(AggZip).Returns(false);

        var ex = Assert.Throws<FileNotFoundException>(() => _factory.Create("model", ModelZip, "agg", AggZip));

        Assert.That(ex!.FileName, Is.EqualTo(AggZip));
    }

    [TestCase("", ModelZip)]
    [TestCase("model", "")]
    public void Create_fails_when_a_value_is_missing(string sessionType, string zip)
    {
        Assert.Throws<ArgumentException>(() => _factory.Create(sessionType, zip, "agg", AggZip));
    }

    [Test]
    public void Create_propagates_a_read_error()
    {
        _fileManager.OpenRead(ModelZip).Throws(new IOException("disk error"));

        Assert.Throws<IOException>(() => _factory.Create("model", ModelZip, "agg", AggZip));
    }

    private static Stream Content(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));
}
