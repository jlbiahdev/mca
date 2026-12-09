# Tickets techniques — paramètres techniques en base et XCat

Les règles fonctionnelles de XCat sont dans `TICKETS.md`. Ce document liste, ticket par ticket, ce qu'il faut coder ou reprendre du POC dans l'API et le runner.

Assembly du catalogue : `Styx.Infrastructure.XGridCatalog`, notée `XGC`. Tests : `XGC.Tests` (dans le build), `XGC.IntegrationTests` (hors build, lancé à la main).

## Ordre de livraison

1. **BUG** — un run reste bloqué quand le runner échoue hors des jobs de run.
   - **REFACTO** (backlog, sans dépendance) — infrastructure HpcLite séparée du domaine.
2. **TS1 à TS4** — les paramètres techniques quittent `settings.json`.
3. **XCat T1, T3, T4**, puis T5 plus tard. L'ancien XCat T2 (chemins des zips dans `settings.json`) est absorbé par TS2.

Migration sans rupture : l'API écrit déjà en base et dans le fichier ; TS3 bascule le runner sur la base, TS4 retire la section du fichier. L'API et le runner peuvent donc être déployés séparément.

## Décisions

- Aucun secret en base ni dans `settings.json`.
- SgConnect (identifiants et paramètres de connexion) : configuration du runner et variables d'environnement, pas de table.
- Les paramètres techniques propres au job sont déjà en base dans le POC : table `model_job_xgrid_settings`, `XgridSettingsRepository` (Styx.Infrastructure), `ModelJobService.InsertTechnicalSettingsAsync`.
- Le secret SgConnect figure aujourd'hui en dur dans `SettingsBuilder` (donc dans l'historique git), en base et dans les `settings.json` : il doit être renouvelé.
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

- Dans le `catch` du bloc principal, avant le `finally` : les `data_job` non terminés du `model_job` passent à `Failed` (même règle que `ModelJobRepository.FailDataJobsAsync` du scheduler ; l'état du run ne dépend que des `data_job`). Les états terminaux (`Finished`, `Failed`, `Canceled`) ne changent pas. Le message de l'exception est journalisé (`data_job` n'a pas de colonne pour lui).
- Nouveau `ModelJobStateRepository` dans `Styx.Application.HpcLite.Domain`, à côté de `SqlConnectionFactory`, qui reçoit `FailDataJobsAsync` et `ClearRunnerAsync`, aujourd'hui en double dans le `ModelJobRepository` du scheduler et le `JobRepository` du runner ; les deux copies sont supprimées. Le runner l'appelle via `RunFailureHandler.MarkRunFailedAsync` (voir `runner/` et `hpclite-domain/`).
- Choix assumé : un repository dans le projet de domaine, comme `SqlConnectionFactory` aujourd'hui. Le ticket REFACTO rétablira la séparation.
- Région 6 : l'erreur est journalisée en `Error`, puis relancée après la fermeture de la session de storage ; elle fait échouer le run de la même façon.
- Si la mise en échec échoue elle-même : journalisation en `Error`, et le runner est désenregistré quoi qu'il arrive.

### Critères d'acceptation

- [ ] Une exception levée avant `SubmitJobsAsync` laisse le `model_job` à `Failed` ; le message est dans le journal du runner.
- [ ] Un échec du stockage concurrent fait échouer le run.
- [ ] Les `data_job` déjà terminés gardent leur état.
- [ ] Le runner revient à `idle` dans tous les cas.

### Tests (simulés)

`RunFailureHandlerTests` : la mise en échec est appelée ; si elle lève une exception, celle-ci est journalisée et n'est pas propagée (le désenregistrement a donc lieu).

Code de référence : `runner/Services/RunFailureHandler.cs`, `runner/tests/RunFailureHandlerTests.cs`, extraits dans `runner/MODIFICATIONS.md`.

Hors périmètre : erreurs antérieures à l'enregistrement du runner (`settings.json` illisible).

---

## REFACTO (backlog) — Infrastructure HpcLite séparée du domaine

### Constat

`Styx.Application.HpcLite.Domain`, partagé par tous les projets HpcLite, contient de l'accès aux données : `SqlConnectionFactory` et, depuis le BUG, `ModelJobStateRepository`. Le domaine dépend donc de Dapper et Npgsql. Chaque projet HpcLite garde par ailleurs ses propres repositories, avec des requêtes qui se recoupent.

### Attendu

- Nouveau projet `Styx.Application.HpcLite.Infrastructure`, référencé par le scheduler, l'agent si besoin, et le runner.
- Y déplacer `SqlConnectionFactory`, `ModelJobStateRepository` et les autres requêtes partagées entre scheduler et runner.
- `Styx.Application.HpcLite.Domain` ne contient plus que des modèles et des interfaces, sans dépendance à Dapper ni Npgsql.
- Aucun changement de comportement.

### Critères d'acceptation

- [ ] `Styx.Application.HpcLite.Domain` ne référence plus Dapper ni Npgsql.
- [ ] Aucune requête SQL en double entre scheduler et runner.
- [ ] Build et tests verts ; scheduler, agent et runner fonctionnent comme avant.

---

## TS1 — SgConnect hors de l'API et de la base

Ordre de livraison :
1. **Runner** : `XGridContext` construit à partir de la section `SgConnect` du `appsettings.json` du runner (`Scope`, `Environment`) ; `ClientId` et `ClientSecret` lus dans `SGCONNECT_CLIENT_ID` et `SGCONNECT_CLIENT_SECRET` (déjà géré par `XGridContext`). Les valeurs de `settings.json` ne sont plus lues.
2. **API** : suppression de `TechnicalSettings.SgConnect`, `SgConnectConfig` et `SettingsBuilder.BuildSgConnectConfig` (identifiants en dur) ; colonnes `sg_connect_*` retirées des requêtes de `XgridSettingsRepository`.
3. **Base** : suppression des quatre colonnes `sg_connect_*` de `model_job_xgrid_settings`.
4. **Exploitation** : renouveler le secret, poser les deux variables sur les machines HpcLite, supprimer les anciens `settings.json` du partage.

Tests : erreur explicite si l'identifiant ou le secret manque (déjà dans `XGridContext`) ; `settings.json` et la table ne contiennent plus aucun identifiant.

Extraits : `runner/MODIFICATIONS.md`.

## TS2 — Chemins des packages dans les paramètres techniques (API)

Les paramètres techniques sont déjà enregistrés en base dans le POC (`model_job_xgrid_settings`). Reste la partie XCat :
- colonnes `model_zip` et `aggregator_zip` dans `model_job_xgrid_settings` ;
- propriétés correspondantes dans `TechnicalSettings` et requêtes de `XgridSettingsRepository` (insertion, upsert, lecture) ;
- valeurs calculées au moment de `InsertTechnicalSettingsAsync` : `model_zip` = `{dossier modèle}\OmenLaunch\bin\publish\omenmodel.zip` ; `aggregator_zip` = `{dossier de aggregatorPath}\aggregator.zip`. L'API ne vérifie pas leur présence.

Tests : calcul des deux chemins ; aller-retour en base (projet d'intégration, hors build).

## TS3 — Le runner lit ses paramètres techniques en base

- Le runner référence `Styx.Infrastructure` et réutilise `XgridSettingsRepository.GetByModelJobIdAsync(inputs.JobSettings.MainJob.Id)`, appelé juste après le chargement de la configuration et avant la construction du host.
- Remplace les usages de `inputs.TechnicalSettings` : `JobContext` RUN et AGG (`SessionMetaData`), `OmenBinary`, `AggregBinary`, `ConcurrentStorageAndRun` (aujourd'hui lu à la racine de `SchedulerRequest`, donc toujours `false` ; sans effet tant que XGrid n'a pas implémenté le mode concurrent).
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

Préalables : BUG, TS2 et TS3.

**Base de données** : `database/001_xcat_packages.sql` ; `ModelPackageId` et `AggregatorPackageId` (nullables) sur `ModelJob`.

| Dossier XGC | Fichier |
|---|---|
| `Packages/` | `PackageType`, `PackageDefinition`, `RunPackages`, `PackageHash` |
| `Packages/` | `RunPackagesFactory` (nouveau) : `Create(modelSessionType, modelZip, aggSessionType, aggZip)`, vérifie les zips (`FileExists`) et calcule les empreintes (`OpenRead`) |
| `Interfaces/` | `IPackageCatalog`, `IPackageDeployer` |
| `Catalog/` | `PackageCatalogRepository` (style `XgridSettingsRepository` : `SqlConnectionFactory`, interface `IPackageCatalog`), `ModelJobPackages` |
| `Publishing/` | `PackagePublisher` |
| racine | `XCatOptions` (`Enabled`, `false` par défaut), `XCatServiceCollectionExtensions` |

**Runner (`Program.cs`)**
- `ConfigureServices` : `AddXCat(options)` ; `SqlConnectionFactory` de `Styx.Infrastructure.Factories` et `IFileManager` doivent être enregistrés (le premier est aussi nécessaire à TS3).
- Région « 1 bis) Packages », entre « Data Initialization » et « Storage », si `XCat:Enabled` vaut `true` : `RunPackagesFactory.Create(…)` avec les SessionType et les chemins lus dans `model_job_xgrid_settings` (TS3), puis `PackagePublisher.PublishAsync(modelJobId, packages, ct)`.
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
