# Modifications de l'existant — BUG et TS1

Extraits à reporter dans le code existant (runner et API). Les classes nouvelles sont dans `Services/` et `tests/`.

## BUG — Run bloqué quand le runner échoue hors des jobs de run

### Runner, `Repositories/JobRepository.cs`

Même règle que `ModelJobRepository.FailDataJobsAsync` du scheduler, dans le style du runner :

```csharp
/// <summary>Passe à Failed les data_job non terminés d'un model_job (même règle que le scheduler).</summary>
public async Task FailDataJobsAsync(long modelJobId)
{
    try
    {
        await using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync(
            @"UPDATE public.data_job SET state='Failed', change_date_time=NOW()
              WHERE parent_model_id=@modelJobId
              AND state NOT IN ('Finished','Failed','Canceled')",
            new { modelJobId });
    }
    catch (Exception x)
    {
        throw new DatabaseException(x);
    }
}
```

### Runner, `Program.cs`

```csharp
// Avant « 2) Storage »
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

// catch principal
catch (Exception x)
{
    logger.Error(x, "An error occurred in the Runner");
    await RunFailureHandler.MarkRunFailedAsync(
        () => modelJobRepo.FailDataJobsAsync(modelJobId),
        ex => logger.Error(ex, "Unable to mark model_job {ModelJobId} as failed", modelJobId));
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
