using Styx.Infrastructure.XGridCatalog.Interfaces;
using System.IO.Abstractions;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Deployment;

/// <summary>
/// T2 — Déploie un package sur Azure via l'API XGrid, en deux appels :
/// 1. upload du zip (toujours) ;
/// 2. rattachement du package à son SessionType (seulement au premier déploiement de ce nom).
/// </summary>
public sealed class XGridPackageDeployer : IPackageDeployer
{
    // XGrid est la façade ; la plateforme enregistrée est la cible derrière.
    public const string PlatformName = "Azure";

    private readonly HttpClient _httpClient;
    private readonly IFileSystem _fileSystem;
    private readonly XGridOptions _options;

    public XGridPackageDeployer(HttpClient httpClient, IFileSystem fileSystem, XCatOptions options)
    {
        _httpClient = httpClient;
        _fileSystem = fileSystem;
        _options = options.XGrid;
    }

    public string Platform => PlatformName;

    public async Task DeployAsync(PackageDefinition package, bool isFirstDeploymentOfName, CancellationToken cancellationToken)
    {
        await UploadAsync(package, cancellationToken);

        if (isFirstDeploymentOfName)
        {
            await LinkAsync(package, cancellationToken);
        }
    }

    private async Task UploadAsync(PackageDefinition package, CancellationToken cancellationToken)
    {
        string url = BuildUrl($"data/deploy/{Uri.EscapeDataString(package.Name)}");

        // Le zip est envoyé en flux : il n'est jamais chargé entièrement en mémoire.
        await using Stream zip = _fileSystem.File.OpenRead(package.ZipPath);
        using var content = new StreamContent(zip);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");

        await SendAsync(url, content, $"upload du package {package.Name}", cancellationToken);
    }

    private async Task LinkAsync(PackageDefinition package, CancellationToken cancellationToken)
    {
        string url = BuildUrl("data/packages/link");
        string[] services = package.Type == PackageType.Model ? _options.ModelServices : _options.AggregatorServices;

        using var content = JsonContent.Create(new
        {
            packageName = package.Name,
            sessionType = package.SessionType,
            services
        });

        await SendAsync(url, content, $"rattachement du package {package.Name}", cancellationToken);
    }

    private string BuildUrl(string path)
    {
        string baseUrl = _options.BaseUrl.TrimEnd('/');
        string clientId = Uri.EscapeDataString(_options.ClientId);
        string email = Uri.EscapeDataString(_options.Email);
        return $"{baseUrl}/api/v1/{_options.Environment}/{path}?clientId={clientId}&email={email}";
    }

    private async Task SendAsync(string url, HttpContent content, string operation, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsync(url, content, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Annulation non demandée par l'appelant : c'est le timeout du HttpClient.
            throw new PackageDeploymentException($"XGrid : délai dépassé ({operation}).", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new PackageDeploymentException($"XGrid injoignable ({operation}).", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new PackageDeploymentException(
                    $"XGrid a refusé la demande ({operation}) : {(int)response.StatusCode} {response.ReasonPhrase}. {body}");
            }
        }
    }
}
