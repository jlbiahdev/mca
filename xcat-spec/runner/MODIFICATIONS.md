# Modifications de l'existant — BUG et TS1

Extraits à reporter dans le code existant (runner et API). Les classes nouvelles sont dans `Services/` et `tests/`.

## BUG — Erreur du runner hors des jobs de run

Règle : une erreur liée au run fait passer le run à `Failed` ; une erreur système remet le run en file (un autre runner le reprend).

### Nouvelles classes

- `hpclite-domain/Exceptions/RunFailedException.cs` : erreur liée au run. Toute autre exception est une erreur système.
- `hpclite-domain/Repositories/ModelJobStateRepository.cs` : `FailDataJobsAsync`, `RequeueRunningDataJobsAsync` et `ClearRunnerAsync`, partagés par le scheduler et le runner.
- `runner/Services/RunStateHandler.cs` : exécute la mise à jour d'état sans jamais lever (l'erreur est journalisée), pour que le désenregistrement ait toujours lieu. Classe séparée de `Program.cs` pour être testable (`runner/tests/RunStateHandlerTests.cs`).

Si `Styx.Application.HpcLite.Domain` ne référence pas encore `Styx.Common` (pour `DatabaseException`), ajouter la référence ; Dapper aussi s'il n'y est pas.

### Suppression des doublons

- Scheduler, `ModelJobRepository` : supprimer `FailDataJobsAsync` et `ClearRunnerAsync` ; `WatchdogService` et les autres appelants utilisent `ModelJobStateRepository`.
- Runner, `JobRepository` : supprimer `ClearRunnerAsync` ; `RunnerRegistrationService` utilise `ModelJobStateRepository`.
- Enregistrer `ModelJobStateRepository` (singleton) dans le scheduler et dans le runner. Le scheduler doit alors disposer d'un `SqlConnectionFactory` construit sur `StyxConnection`, comme le runner.

### Erreurs liées au run : lever `RunFailedException`

- `JobGraphOrchestrator.ValidateNoCycle` : `throw new RunFailedException("Cycle détecté dans les dépendances.")` au lieu de `InvalidOperationException`.
- Les autres contrôles qui relèvent du run (entrée sélectionnée introuvable, par exemple) font de même.
- XCat T3 : dans la région « 1 bis) Packages », un zip ou un paramètre manquant (`FileNotFoundException`, `ArgumentException` levées par `RunPackagesFactory`) est relancé en `RunFailedException`.

### Runner, `Program.cs`

```csharp
// Avant « 2) Storage »
var modelJobStateRepo = host.Services.GetRequiredService<ModelJobStateRepository>();
Exception? concurrentStorageError = null;

// Région 6 : l'erreur n'est plus masquée en Debug
catch (Exception ex)
{
    logger.Error(ex, "Concurrent storage failed");
    concurrentStorageError = ex;
}

// Après la région 7 (session de storage fermée)
if (concurrentStorageError is not null)
    ExceptionDispatchInfo.Throw(concurrentStorageError);

// Erreur liée au run : le run échoue
catch (RunFailedException x)
{
    logger.Error(x, "Run failed");
    await RunStateHandler.TryUpdateAsync(
        () => modelJobStateRepo.FailDataJobsAsync(modelJobId),
        ex => logger.Error(ex, "Unable to mark model_job {ModelJobId} as failed", modelJobId));
}
// Erreur système : le run est remis en file (le finally détache ensuite le runner)
catch (Exception x)
{
    logger.Error(x, "An error occurred in the Runner");
    await RunStateHandler.TryUpdateAsync(
        () => modelJobStateRepo.RequeueRunningDataJobsAsync(modelJobId),
        ex => logger.Error(ex, "Unable to requeue model_job {ModelJobId}", modelJobId));
}
```

L'erreur du stockage concurrent est relancée après la fermeture de la session, pour que la session soit toujours fermée.

## TS1 — SgConnect hors de l'API et de la base

### 1. Runner, `Program.cs` (`ConfigureServices`)

```csharp
services.AddSingleton(_ => new XGridContext(
    configuration.GetSection("SgConnect").Get<SgConnectDto>() ?? new SgConnectDto()));
```

### Runner, `appsettings.json`

```json
"SgConnect": { "Scope": "api.xgrid.v1", "Environment": "UAT" }
```

`ClientId` et `ClientSecret` restent absents : `XGridContext` les lit dans `SGCONNECT_CLIENT_ID` et `SGCONNECT_CLIENT_SECRET`.

### 2. API (après déploiement du runner)

- `Styx.Domain.HpcLite.Model.TechnicalSettings` : supprimer `SgConnect` et la classe `SgConnectConfig`.
- `SettingsBuilder` : supprimer `BuildSgConnectConfig` (identifiants en dur) et `SgConnect = …` dans `BuildDefault` et `Build`.
- `XgridSettingsRepository` : retirer `sg_connect_client_id`, `sg_connect_client_secret`, `sg_connect_scope`, `sg_connect_environment` des requêtes (insertion, upsert, lecture), de `ToDbParams` et de `Map`.
- Runner, `Models/SchedulerRequest.cs` : `TechnicalDataDto.SgConnect` n'est plus utilisé (supprimé en TS4).

### 3. Base (après déploiement de l'API)

```sql
ALTER TABLE model_job_xgrid_settings
  DROP COLUMN sg_connect_client_id,
  DROP COLUMN sg_connect_client_secret,
  DROP COLUMN sg_connect_scope,
  DROP COLUMN sg_connect_environment;
```

### 4. Exploitation

- Renouveler le secret : il figure dans le code et l'historique git, dans la base et dans les `settings.json` du partage.
- Poser `SGCONNECT_CLIENT_ID` et `SGCONNECT_CLIENT_SECRET` sur les machines HpcLite.
- Supprimer les anciens `settings.json` du partage.
