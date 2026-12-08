# Tickets techniques — paramètres techniques en base et XCat

Les règles fonctionnelles de XCat sont dans `TICKETS.md`. Ce document liste, ticket par ticket, ce qu'il faut coder ou reprendre du POC dans l'API et le runner.

Assembly du catalogue : `Styx.Infrastructure.XGridCatalog`, notée `XGC`. Tests : `XGC.Tests` (dans le build), `XGC.IntegrationTests` (hors build, lancé à la main).

## Ordre de livraison

1. **BUG** — un run reste bloqué quand le runner échoue hors des jobs de run.
2. **TS1 à TS4** — les paramètres techniques quittent `settings.json`.
3. **XCat T1, T3, T4**, puis T5 plus tard. L'ancien XCat T2 (chemins des zips dans `settings.json`) est absorbé par TS2.

Migration sans rupture : TS2 écrit à la fois en base et dans le fichier, TS3 bascule le runner sur la base, TS4 retire la section du fichier. L'API et le runner peuvent donc être déployés séparément.

## Décisions

- Aucun secret en base ni dans `settings.json`.
- SgConnect (identifiants et paramètres de connexion) : configuration du runner et variables d'environnement, pas de table.
- Les paramètres techniques propres au job sont en base (aucune table n'existe aujourd'hui).
- `XGridClient` n'est pas modifié.
- La plateforme enregistrée dans `package_deployment.platform` est la cible derrière XGrid : `Azure`, puis `Symphony`.
- Pas de `System.IO.Abstractions` : les accès disque passent par `IFileManager`, simulé dans les tests.

## Points d'attention

- `IFileManager` reçoit `Stream OpenRead(string path)` (XCat T3) et `string ReadAggregatorPath(string configXmlPath)` (XCat T1).
- Le runner doit avoir `IFileManager` dans son conteneur d'injection (à vérifier lors de XCat T3).

---

## BUG — Un run reste bloqué quand le runner échoue hors des jobs de run

### Constat

Dans `Styx.Application.HpcLite.Runner/Program.cs`, toute exception levée dans le bloc principal (de « Data Initialization » à « Storage session close ») tombe dans `catch (Exception x)`, qui se contente de journaliser. Le `finally` arrête ensuite le heartbeat et remet le runner à `idle`. Aucun `data_job` ni aucune `data_task` du `model_job` ne passe en `Failed`.

Conséquences :
- l'état du `model_job`, calculé à partir de ses `data_job`, n'atteint jamais un état terminal ;
- le `WatchdogService` ne détecte rien, puisque le runner s'est désenregistré proprement ;
- l'utilisateur voit le run « en cours » indéfiniment.

Erreurs concernées : `ValidateNoCycle`, `InitPlaceHoldersForAllDataAsync`, `StoreAllAsync` en mode séquentiel, ouverture de session XGrid, et bientôt le déploiement des packages. Les échecs propres à un job de run sont déjà gérés par `RunJobService.FailJobAsync`.

Cas aggravant (région 6, `ConcurrentStorageAndRun`) : une erreur du stockage concurrent est journalisée en `Debug` seulement ; le run se termine comme s'il avait réussi.

### Reproduction

1. Lancer un run dont le stockage échoue (par exemple, `InputRootPath` inaccessible).
2. Journal du runner : « An error occurred in the Runner », puis « status reset to idle ».
3. En base : les `data_job` ne sont pas en `Failed`, le run n'est jamais terminé.

### Attendu

- Dans le `catch` du bloc principal, avant le `finally` : les `data_job` et `data_task` non terminés du `model_job` passent à `Failed` avec le message de l'exception. Les états terminaux (`Finished`, `Failed`, `Canceled`) ne changent pas.
- Réutiliser `ModelJobRepository.FailDataJobsAsync` du scheduler (le déplacer ou l'exposer au runner), sans nouvelle logique.
- Région 6 : l'erreur est journalisée en `Error` et fait échouer le run de la même façon.
- Si la mise en échec échoue elle-même : journalisation en `Error`, et le runner est désenregistré quoi qu'il arrive.

### Critères d'acceptation

- [ ] Une exception levée avant `SubmitJobsAsync` laisse le `model_job` à `Failed`, avec le message de l'erreur.
- [ ] Un échec du stockage concurrent fait échouer le run.
- [ ] Les `data_job` déjà terminés gardent leur état.
- [ ] Le runner revient à `idle` dans tous les cas.

### Tests (simulés)

- Exception dans le pipeline : mise en échec du `model_job`, puis désenregistrement.
- Exception du stockage concurrent : mise en échec.
- La mise en échec lève une exception : le désenregistrement a quand même lieu.

Hors périmètre : erreurs antérieures à l'enregistrement du runner (`settings.json` illisible).

---

## TS1 — Paramètres SgConnect hors de `settings.json`

- Runner : `XGridContext` est construit à partir de la configuration du runner, et non plus de `inputs.TechnicalSettings.SgConnect` :
  - `Scope` et `Environment` dans le `appsettings.json` du runner, section `SgConnect` ;
  - `ClientId` et `ClientSecret` dans les variables d'environnement `SGCONNECT_CLIENT_ID` et `SGCONNECT_CLIENT_SECRET`, déjà lues par `XGridContext`.
- Exploitation : poser ces variables sur les machines HpcLite et renouveler le secret actuellement exposé.
- Tests : erreur explicite si l'identifiant ou le secret manque.

## TS2 — Paramètres techniques du job en base (API)

**Base de données** : table `model_job_technical_settings`, une ligne par `model_job` (clé étrangère) :
- run : `run_command_name`, `run_service_id`, `run_session_type` ;
- agrégation : `agg_command_name`, `agg_service_id`, `agg_session_type` ;
- `omen_binary`, `aggreg_binary`, `concurrent_storage_and_run` ;
- XCat : `model_zip`, `aggregator_zip`.

**Code**
- `ITechnicalSettingsRepository` : `InsertAsync(…)` et `GetByModelJobIdAsync(long modelJobId)`, en Dapper sur le modèle des repositories existants.
- L'API enregistre ces valeurs au moment où elle génère `settings.json`. Elle continue d'écrire la section `TechnicalSettings` dans le fichier jusqu'à TS4.
- `model_zip` = `{dossier modèle}\OmenLaunch\bin\publish\omenmodel.zip` ; `aggregator_zip` = `{dossier de aggregatorPath}\aggregator.zip`. L'API ne vérifie pas leur présence.

**Tests** : correspondance entre valeurs calculées et colonnes ; mêmes valeurs en base et dans le fichier ; calcul des deux chemins.

## TS3 — Le runner lit ses paramètres techniques en base

- `Program.cs`, juste après le chargement de la configuration et avant la construction du host : `GetByModelJobIdAsync(inputs.JobSettings.MainJob.Id)`.
- Remplace les usages de `inputs.TechnicalSettings` : `JobContext` RUN et AGG (`SessionMetaData`), `OmenBinary`, `AggregBinary`, `ConcurrentStorageAndRun`.
- Ligne absente : erreur explicite ; le run passe à `Failed` grâce au BUG corrigé.
- Tests : contextes construits à partir d'un repository simulé ; erreur si la ligne manque.

## TS4 — Retirer `TechnicalSettings` de `settings.json`

- Préalable : TS3 déployé sur toutes les machines.
- L'API n'écrit plus la section ; `SettingsFile` perd sa propriété `TechnicalSettings` et les classes qui ne servaient qu'à elle sont supprimées.
- Fin : le `settings.json` ne contient plus que `JobSettings`.

---

## XCat T1 — Déplacer le calcul des SessionType dans XGC

| Depuis | Vers |
|---|---|
| `Styx.Infrastructure/Builders/XGridSessionTypeBuilder.cs` | `XGC/Naming/XGridSessionTypeBuilder.cs` (namespace `…XGridCatalog.Naming`) |

- `IFileManager` : ajouter `string ReadAggregatorPath(string configXmlPath)` ; l'implémentation reprend le code privé actuel du builder.
- Builder : rendre publique `BuildAggregationSessionTypeFromAggregatorPath(aggregatorPath, aggregatorRootPath, aggregBinary)` ; supprimer `BuildAggregationSessionType(configXmlPath, …)` et `ReadAggregatorPath`.
- Appelant (API) : `fileManager.FileExists(configXmlPath)` (même erreur qu'aujourd'hui), puis `fileManager.ReadAggregatorPath(…)`, puis le builder.
- Tests (fonctions pures) : `BuildRunSessionType` par famille de job ; `dotnetcore8.0\v3.0.0\OmenAggregatorLaunch.exe`, `framework4.7.2\V1.0.5.2\OmenAggregatorLaunch.exe` ; erreurs : hors racine, ne se termine pas par `AggregBinary`, version vide.
- Fin : `settings.json` identique avant et après.

## XCat T3 — Catalogue et déploiement côté runner (fonction désactivée)

Préalables : BUG et TS3.

**Base de données** : `database/001_xcat_packages.sql` ; `ModelPackageId` et `AggregatorPackageId` (nullables) sur `ModelJob`.

| Dossier XGC | Fichier |
|---|---|
| `Packages/` | `PackageType`, `PackageDefinition`, `RunPackages`, `PackageHash` |
| `Packages/` | `RunPackagesFactory` (nouveau) : `Create(modelSessionType, modelZip, aggSessionType, aggZip)`, vérifie les zips (`FileExists`) et calcule les empreintes (`OpenRead`) |
| `Interfaces/` | `IPackageCatalog`, `IPackageDeployer` |
| `Catalog/` | `PackageCatalogRepository`, `ModelJobPackages` |
| `Publishing/` | `PackagePublisher` |
| racine | `XCatOptions` (`Enabled`, `false` par défaut), `XCatServiceCollectionExtensions` |

**Runner (`Program.cs`)**
- `ConfigureServices` : `AddXCat(connectionString, options)`.
- Région « 1 bis) Packages », entre « Data Initialization » et « Storage », si `XCat:Enabled` vaut `true` : `RunPackagesFactory.Create(…)` avec les SessionType et les chemins lus en base (TS3), puis `PackagePublisher.PublishAsync(modelJobId, packages, ct)`.
- Toute exception remonte ; le BUG corrigé fait passer le run à `Failed`.

**Tests** : `PackagePublisherTests` (déployeurs factices), `RunPackagesFactoryTests` (`IFileManager` simulé). Hors build : `PackageCatalogRepositoryTests`.

## XCat T4 — Déploiement sur Azure via l'API XGrid (activation)

- Préalable : réponses de l'équipe XGrid (`services`, `link`, `version`, taille, timeout, écrasement pendant un run, contraintes sur les noms).
- `Deployment/XGridPackageDeployer.cs` : `Platform = "Azure"`, appel `deploy`, puis `link` au premier déploiement d'un nom.
- Authentification : `HttpClient` construit avec `SgConnectAuthHandler` et `SgConnectTokenProvider` de XGrid-Client (si publics), à partir des mêmes paramètres SgConnect que `XGridContext`. `XGridClient` n'est pas modifié.
- `Deployment/PackageDeploymentException.cs`.
- Runner : `services.AddXGridPackageDeployer(authHandler, xcatOptions)` (gestionnaire authentifié construit à partir des paramètres SgConnect).
- Activation : `XCat:Enabled` à `true`.
- Tests : `XGridPackageDeployerTests` (faux `HttpMessageHandler`).

## XCat T5 — Déploiement sur Symphony

À rédiger quand les informations sur les scripts seront disponibles : seconde implémentation de `IPackageDeployer`, `Platform = "Symphony"`.
