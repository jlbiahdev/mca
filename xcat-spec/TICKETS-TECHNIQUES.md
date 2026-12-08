# XCat — Tickets techniques

Complètent les tickets fonctionnels (`TICKETS.md`), qui portent les règles. Chaque ticket liste les classes à reprendre du dépôt du POC dans le dépôt de l'API, et les modifications à faire dans l'existant.

Assembly : `Styx.Infrastructure.XGridCatalog`, notée `XGC` ci-dessous. Tests : `XGC.Tests` (dans le build), `XGC.IntegrationTests` (hors build, lancé à la main).

Les fichiers de référence sont dans `xcat-spec/`, déjà sous ce nom et avec les interfaces dans `Interfaces/`.

XGrid est la façade devant Azure et Symphony : la plateforme enregistrée dans `package_deployment.platform` est la cible derrière XGrid (`Azure`, puis `Symphony` avec T3).

## Où mettre les interfaces

Dans l'assembly, dossier `Interfaces/` : `IPackageCatalog` et `IPackageDeployer` ne sont utilisées que par `PackagePublisher`, dans la même assembly.

Exception : si le code de soumission est dans une couche qui ne peut pas référencer l'infrastructure, placer dans `Styx.Domain` deux interfaces d'entrée, `IRunPackageResolver` et `IPackagePublisher`, avec les types qu'elles utilisent (`RunPackages`, `PackageDefinition`, `PackageType`). S'il existe déjà une convention dans Styx, la suivre.

---

## T1 — Identification des packages d'un run

**Créer le projet** `XGC` (.NET 8). Références : Dapper, Npgsql, System.IO.Abstractions, aux versions déjà utilisées dans la solution.

| Dossier | Fichier | Contenu |
|---|---|---|
| `Packages/` | `PackageType.cs` | `enum PackageType { Model, Aggregator }` |
| `Packages/` | `PackageDefinition.cs` | `record PackageDefinition(string Name, PackageType Type, string ZipPath, string Hash)`, avec `SessionType => Name` |
| `Packages/` | `RunPackages.cs` | `record RunPackages(PackageDefinition Model, PackageDefinition Aggregator)` |
| `Packages/` | `PackageException.cs` | Exception de ce ticket |
| `Packages/` | `JobActivity.cs` | `static string For(string jobType)` |
| `Packages/` | `PackageHash.cs` | `static string Compute(Stream content)` |
| `Packages/` | `RunPackageResolver.cs` | `RunPackageResolver(IFileSystem, XCatOptions)`, `RunPackages Resolve(string jobType, string modelFolder)` |
| racine | `XCatOptions.cs` | `AggregatorRootPath` seul (la partie XGrid vient avec T2) |

**Adapter** : brancher `JobActivity` sur le type de job existant dans Styx.

**Tests** (`XGC.Tests`) : `PackageHashTests.cs`, `RunPackageResolverTests.cs`.

**Fin** : `dotnet build` et `dotnet test` verts.

---

## T2 — Déploiement XGrid

| Dossier | Fichier | Contenu |
|---|---|---|
| `Interfaces/` | `IPackageDeployer.cs` | `string Platform { get; }`, `Task DeployAsync(PackageDefinition, bool isFirstDeploymentOfName, CancellationToken)` |
| `Deployment/` | `PackageDeploymentException.cs` | Exception de ce ticket |
| `Deployment/` | `XGridPackageDeployer.cs` | `XGridPackageDeployer(HttpClient, IFileSystem, XCatOptions)`, constante `PlatformName = "Azure"` (déploiement sur Azure via l'API XGrid) |
| racine | `XCatOptions.cs` | Ajout de `XGridOptions` : `BaseUrl`, `Environment`, `ClientId`, `Email`, `ModelServices`, `AggregatorServices`, `TimeoutSeconds` |

**Préalable** : réponses de l'équipe XGrid aux 7 questions (ticket fonctionnel T2).

**Tests** : `XGridPackageDeployerTests.cs` (faux `HttpMessageHandler`).

---

## T3 — Déploiement Symphony

À rédiger quand les informations sur les scripts seront disponibles : seconde implémentation de `IPackageDeployer`.

---

## T4 — Catalogue et branchement dans la soumission

| Dossier | Fichier | Contenu |
|---|---|---|
| `Interfaces/` | `IPackageCatalog.cs` | `LockPackageNameAsync`, `GetOrCreatePackageIdAsync`, `IsDeployedAsync`, `IsNameDeployedAsync`, `AddDeploymentAsync`, `SetModelJobPackagesAsync` |
| `Catalog/` | `PackageCatalogRepository.cs` | Implémentation Dapper, verrou `pg_advisory_lock` |
| `Catalog/` | `ModelJobPackages.cs` | Lecture des packages d'un run |
| `Publishing/` | `PackagePublisher.cs` | `PublishAsync(long modelJobId, RunPackages, CancellationToken)` |
| racine | `XCatServiceCollectionExtensions.cs` | `AddXCat(connectionString, options)` |

**Base de données** : `database/001_xcat_packages.sql`, via le mécanisme de migration existant.

**Modifications de l'existant**
- `ModelJob` : ajouter `long? ModelPackageId` et `long? AggregatorPackageId`.
- API : ajouter la référence au projet `XGC`.
- `Program.cs` : appeler `AddXCat(...)` ; ajouter la section `XCat` dans `appsettings.json`.
- Soumission : juste avant l'envoi à XGrid, appeler `Resolve` puis `PublishAsync`. En cas d'exception, le run passe en échec et le job n'est pas envoyé.

**Tests** : `PackagePublisherTests.cs`. À part : `PackageCatalogRepositoryTests.cs` dans `XGC.IntegrationTests`, hors de la solution CI.
