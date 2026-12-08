using System.Net;
using System.Text;
using NSubstitute;
using Styx.Domain.Interfaces.Services;
using Styx.Infrastructure.XGridCatalog.Deployment;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Tests;

[TestFixture]
public sealed class XGridPackageDeployerTests
{
    private const string ZipPath = @"C:\packages\omenmodel.zip";

    private static readonly PackageDefinition ModelPackage =
        new("savings_2026.04.01_init", PackageType.Model, ZipPath, new string('a', 64));

    private RecordingHandler _handler = null!;
    private XGridPackageDeployer _deployer = null!;

    [SetUp]
    public void SetUp()
    {
        _handler = new RecordingHandler();
        var fileManager = Substitute.For<IFileManager>();
        fileManager.OpenRead(ZipPath).Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes("zip content")));
        var options = new XCatOptions
        {
            XGrid = new XGridOptions
            {
                BaseUrl = "https://xgrid.example/",
                Environment = "dev-env",
                ClientId = "client-1",
                Email = "team@example.com",
                ModelServices = ["serviceA"],
            }
        };
        _deployer = new XGridPackageDeployer(new HttpClient(_handler), fileManager, options);
    }

    [Test]
    public async Task First_deployment_uploads_then_links()
    {
        await _deployer.DeployAsync(ModelPackage, isFirstDeploymentOfName: true, CancellationToken.None);

        Assert.That(_handler.Requests, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(_handler.Requests[0].Url, Is.EqualTo(
                "https://xgrid.example/api/v1/dev-env/data/deploy/savings_2026.04.01_init?clientId=client-1&email=team%40example.com"));
            Assert.That(_handler.Requests[0].Body, Is.EqualTo("zip content"));
            Assert.That(_handler.Requests[1].Url, Is.EqualTo(
                "https://xgrid.example/api/v1/dev-env/data/packages/link?clientId=client-1&email=team%40example.com"));
            Assert.That(_handler.Requests[1].Body, Does.Contain("\"packageName\":\"savings_2026.04.01_init\""));
            Assert.That(_handler.Requests[1].Body, Does.Contain("\"sessionType\":\"savings_2026.04.01_init\""));
            Assert.That(_handler.Requests[1].Body, Does.Contain("\"services\":[\"serviceA\"]"));
        });
    }

    [Test]
    public async Task Redeployment_only_uploads()
    {
        await _deployer.DeployAsync(ModelPackage, isFirstDeploymentOfName: false, CancellationToken.None);

        Assert.That(_handler.Requests, Has.Count.EqualTo(1));
        Assert.That(_handler.Requests[0].Url, Does.Contain("/data/deploy/"));
    }

    [Test]
    public void Upload_error_stops_before_linking()
    {
        _handler.StatusCodes.Enqueue(HttpStatusCode.InternalServerError);

        var ex = Assert.ThrowsAsync<PackageDeploymentException>(
            () => _deployer.DeployAsync(ModelPackage, isFirstDeploymentOfName: true, CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("500"));
        Assert.That(_handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void Link_error_is_reported()
    {
        _handler.StatusCodes.Enqueue(HttpStatusCode.OK);
        _handler.StatusCodes.Enqueue(HttpStatusCode.BadRequest);

        var ex = Assert.ThrowsAsync<PackageDeploymentException>(
            () => _deployer.DeployAsync(ModelPackage, isFirstDeploymentOfName: true, CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("rattachement"));
    }

    [Test]
    public void Timeout_is_reported_as_a_deployment_error()
    {
        _handler.ThrowTimeout = true;

        var ex = Assert.ThrowsAsync<PackageDeploymentException>(
            () => _deployer.DeployAsync(ModelPackage, isFirstDeploymentOfName: false, CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("délai dépassé"));
    }

    /// <summary>Faux serveur XGrid : enregistre les requêtes et renvoie les codes demandés (200 par défaut).</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(string Url, string Body)> Requests { get; } = [];
        public Queue<HttpStatusCode> StatusCodes { get; } = new();
        public bool ThrowTimeout { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (ThrowTimeout)
            {
                throw new TaskCanceledException("timeout");
            }

            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsoluteUri, body));

            HttpStatusCode status = StatusCodes.Count > 0 ? StatusCodes.Dequeue() : HttpStatusCode.OK;
            return new HttpResponseMessage(status) { Content = new StringContent("server message") };
        }
    }
}
