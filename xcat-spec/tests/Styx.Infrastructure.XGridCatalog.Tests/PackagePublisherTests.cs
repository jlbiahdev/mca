using Styx.Infrastructure.XGridCatalog.Interfaces;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Styx.Infrastructure.XGridCatalog.Catalog;
using Styx.Infrastructure.XGridCatalog.Deployment;
using Styx.Infrastructure.XGridCatalog.Packages;
using Styx.Infrastructure.XGridCatalog.Publishing;

namespace Styx.Infrastructure.XGridCatalog.Tests;

[TestFixture]
public sealed class PackagePublisherTests
{
    private const long ModelJobId = 1001;
    private const long ModelPackageId = 12;
    private const long AggregatorPackageId = 24;

    private static readonly PackageDefinition Model =
        new("savings_2026.04.01_init", PackageType.Model, "omenmodel.zip", new string('a', 64));

    private static readonly PackageDefinition Aggregator =
        new("aggregator_dotnetcore8.0_v3.0.0", PackageType.Aggregator, "aggregator.zip", new string('b', 64));

    private IPackageCatalog _catalog = null!;
    private IPackageDeployer _xgrid = null!;
    private PackagePublisher _publisher = null!;

    [SetUp]
    public void SetUp()
    {
        _catalog = Substitute.For<IPackageCatalog>();
        _catalog.LockPackageNameAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Substitute.For<IAsyncDisposable>());
        _catalog.GetOrCreatePackageIdAsync(Model, Arg.Any<CancellationToken>()).Returns(ModelPackageId);
        _catalog.GetOrCreatePackageIdAsync(Aggregator, Arg.Any<CancellationToken>()).Returns(AggregatorPackageId);

        _xgrid = Substitute.For<IPackageDeployer>();
        _xgrid.Platform.Returns("Azure");

        _publisher = new PackagePublisher(_catalog, [_xgrid]);
    }

    [Test]
    public async Task Unchanged_binaries_are_not_deployed()
    {
        _catalog.IsDeployedAsync(Arg.Any<long>(), "Azure", Arg.Any<CancellationToken>()).Returns(true);

        await Publish();

        await _xgrid.DidNotReceiveWithAnyArgs().DeployAsync(default!, default, default);
        await _catalog.Received(1).SetModelJobPackagesAsync(ModelJobId, ModelPackageId, AggregatorPackageId, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task New_binary_of_a_known_name_is_uploaded_without_linking()
    {
        _catalog.IsDeployedAsync(ModelPackageId, "Azure", Arg.Any<CancellationToken>()).Returns(false);
        _catalog.IsDeployedAsync(AggregatorPackageId, "Azure", Arg.Any<CancellationToken>()).Returns(true);
        _catalog.IsNameDeployedAsync(Model.Name, "Azure", Arg.Any<CancellationToken>()).Returns(true);

        await Publish();

        await _xgrid.Received(1).DeployAsync(Model, false, Arg.Any<CancellationToken>());
        await _xgrid.DidNotReceive().DeployAsync(Aggregator, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task New_name_is_uploaded_and_linked()
    {
        _catalog.IsDeployedAsync(Arg.Any<long>(), "Azure", Arg.Any<CancellationToken>()).Returns(false);
        _catalog.IsNameDeployedAsync(Arg.Any<string>(), "Azure", Arg.Any<CancellationToken>()).Returns(false);

        await Publish();

        await _xgrid.Received(1).DeployAsync(Model, true, Arg.Any<CancellationToken>());
        await _xgrid.Received(1).DeployAsync(Aggregator, true, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Deployment_is_recorded_after_the_deployer_succeeds()
    {
        _catalog.IsDeployedAsync(ModelPackageId, "Azure", Arg.Any<CancellationToken>()).Returns(false);
        _catalog.IsDeployedAsync(AggregatorPackageId, "Azure", Arg.Any<CancellationToken>()).Returns(true);

        await Publish();

        Received.InOrder(() =>
        {
            _xgrid.DeployAsync(Model, Arg.Any<bool>(), Arg.Any<CancellationToken>());
            _catalog.AddDeploymentAsync(ModelPackageId, "Azure", Arg.Any<CancellationToken>());
            _catalog.SetModelJobPackagesAsync(ModelJobId, ModelPackageId, AggregatorPackageId, Arg.Any<CancellationToken>());
        });
    }

    [Test]
    public async Task Each_package_is_published_under_its_name_lock()
    {
        _catalog.IsDeployedAsync(Arg.Any<long>(), "Azure", Arg.Any<CancellationToken>()).Returns(true);

        await Publish();

        await _catalog.Received(1).LockPackageNameAsync(Model.Name, Arg.Any<CancellationToken>());
        await _catalog.Received(1).LockPackageNameAsync(Aggregator.Name, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task XGrid_failure_records_nothing_and_does_not_attach_packages_to_the_run()
    {
        _catalog.IsDeployedAsync(Arg.Any<long>(), "Azure", Arg.Any<CancellationToken>()).Returns(false);
        _xgrid.DeployAsync(Model, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new PackageDeploymentException("XGrid a refusé la demande"));

        Assert.ThrowsAsync<PackageDeploymentException>(Publish);

        await _catalog.DidNotReceiveWithAnyArgs().AddDeploymentAsync(default, default!, default);
        await _catalog.DidNotReceiveWithAnyArgs().SetModelJobPackagesAsync(default, default, default, default);
    }

    [Test]
    public async Task Each_active_platform_is_handled_separately()
    {
        var symphony = Substitute.For<IPackageDeployer>();
        symphony.Platform.Returns("Symphony");
        var publisher = new PackagePublisher(_catalog, [_xgrid, symphony]);
        _catalog.IsDeployedAsync(Arg.Any<long>(), "Azure", Arg.Any<CancellationToken>()).Returns(true);
        _catalog.IsDeployedAsync(Arg.Any<long>(), "Symphony", Arg.Any<CancellationToken>()).Returns(false);

        await publisher.PublishAsync(ModelJobId, new RunPackages(Model, Aggregator), CancellationToken.None);

        await _xgrid.DidNotReceiveWithAnyArgs().DeployAsync(default!, default, default);
        await symphony.Received(1).DeployAsync(Model, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await symphony.Received(1).DeployAsync(Aggregator, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    private Task Publish()
    {
        return _publisher.PublishAsync(ModelJobId, new RunPackages(Model, Aggregator), CancellationToken.None);
    }
}
