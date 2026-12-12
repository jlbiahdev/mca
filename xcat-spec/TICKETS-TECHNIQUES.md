# Tickets techniques — paramètres techniques en base et XCat

Les règles fonctionnelles de XCat sont dans `TICKETS.md`. Ce document liste, ticket par ticket, ce qu'il faut coder ou reprendre du POC dans l'API et le runner.

Assembly du catalogue : `Styx.Infrastructure.XGridCatalog`, notée `XGC`. Tests : `XGC.Tests` (dans le build), `XGC.IntegrationTests` (hors build, lancé à la main).

## Ordre de livraison

1. **BUG** — un run reste bloqué quand le runner échoue hors des jobs de run.
   - **LIMITE** (backlog, après le BUG) — nombre maximal de remises en file.
   - **REFACTO** (backlog, sans dépendance) — infrastructure HpcLite séparée du domaine.
   - **BUG-DISPATCH** (sans dépendance) — le dispatch light est bloqué quand l'agent HpcLite est injoignable.
2. **TS1 à TS4** — les paramètres techniques quittent `settings.json`. *(Terminés le 11/12.)*
3. **Epic « Configuration par environnement »**, à réaliser avant XCat (plus rien ne sera codé sur le POC après XCat) :
   - **SETTINGS** — 4 niveaux de configuration, valeurs personnelles hors du dépôt ;
   - **LOGS** — le chemin des logs NLog est lu dans la configuration ;
   - choix du runner par machine et agent sans `LaunchEnvironment` (ticket GitLab, lié à #69) ;
   - #69 — suppression de `LaunchEnvironment` (avec #68).
4. **XCat T1, T3, T4**, puis T5 plus tard. L'ancien XCat T2 (chemins des zips dans `settings.json`) est absorbé par TS2.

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

- `IFileManager` reçoit `Stream OpenRead(string path)` (XCat T3).
- Le runner doit avoir `IFileManager` dans son conteneur d'injection (à vérifier lors de XCat T3).

---

## BUG — Erreur du runner hors des jobs de run : run bloqué ou relancé sans fin

### Règle

- Une erreur **liée au run** (données, configuration du job) fait passer le run à `Failed`.
- Une erreur **système** (base, réseau, XGrid indisponible, plantage) remet le run en file : un autre runner le reprend.

### Constat

Dans `Styx.Application.HpcLite.Runner/Program.cs`, toute exception du bloc principal tombe dans un seul `catch (Exception x)` qui journalise ; le `finally` désenregistre le runner et `ClearRunnerAsync` vide `model_job.runner_id`. Le scheduler reprend les `model_job` sans runner qui ont des `data_job` en `Queued` (`GetPendingModelJobIdsAsync`). Conséquences :

- **Erreur liée au run** (cycle dans les dépendances, entrée introuvable, bientôt package introuvable) : les `data_job` restent en `Queued`, le run est redistribué, échoue de la même façon, sans fin. Il ne passe jamais à `Failed`.
- **Erreur système après le démarrage de certains jobs** : les `data_job` en `Running` le restent ; le run n'est plus repris par le scheduler et reste bloqué.
- Région 6 (`ConcurrentStorageAndRun`) : l'erreur du stockage concurrent est journalisée en `Debug` seulement.

### Attendu

- Nouvelle exception `RunFailedException` (HpcLite.Domain) pour les erreurs liées au run ; `ValidateNoCycle` et les autres contrôles du run la lèvent.
- `catch (RunFailedException)` : `FailDataJobsAsync` (data_job non terminés à `Failed`) ; le run n'est pas repris.
- `catch (Exception)` : `RequeueRunningDataJobsAsync` (data_job `Running` repassés à `Queued`) ; le `finally` détache ensuite le runner et le scheduler reprend le run.
- La mise à jour d'état ne lève jamais (`RunStateHandler`) : le désenregistrement a toujours lieu.
- Région 6 : l'erreur est journalisée en `Error` et relancée après la fermeture de la session de storage ; elle suit la même règle.
- `FailDataJobsAsync`, `RequeueRunningDataJobsAsync` et `ClearRunnerAsync` sont regroupées dans `ModelJobStateRepository` (HpcLite.Domain, à côté de `SqlConnectionFactory`) ; les copies du scheduler et du runner sont supprimées. Choix assumé (repository dans le domaine), repris par le ticket REFACTO.

### Critères d'acceptation

- [ ] Une `RunFailedException` laisse le run à `Failed`, sans redistribution.
- [ ] Une erreur système repasse les `data_job` `Running` à `Queued` et le run est repris par un autre runner.
- [ ] Les `data_job` déjà terminés gardent leur état.
- [ ] Le runner revient à `idle` dans tous les cas, même si la mise à jour d'état échoue.

### Tests (simulés)

`RunStateHandlerTests` : la mise à jour est appelée ; si elle lève une exception, celle-ci est journalisée et n'est pas propagée.

Code de référence : `hpclite-domain/`, `runner/Services/RunStateHandler.cs`, `runner/tests/RunStateHandlerTests.cs`, extraits dans `runner/MODIFICATIONS.md`.

### Risques connus

- Une erreur système durable relance le run sans fin : voir ticket LIMITE.
- Les jobs déjà soumis à XGrid par le runner défaillant ne sont pas annulés ; le runner suivant les soumet à nouveau (sujet de l'annulation d'un job).

Hors périmètre : erreurs antérieures à l'enregistrement du runner (`settings.json` illisible).

---

## BUG-DISPATCH — Dispatch light bloqué quand l'agent HpcLite est injoignable

### Constat
`JobListenerService` (scheduler) appelle `lightDispatcher` puis `gridDispatcher`, au démarrage et dans `ListenLoopAsync`. Quand l'agent est injoignable, `GridJobDispatchService.TryDispatchAllPendingAsync` ne rend jamais la main : l'appel échoue, le rollback remet le `model_job` et le runner dans leur état initial, le tour suivant les reprend. Au démarrage, le light passe une fois, puis `ListenLoopAsync` ne démarre jamais : aucun NOTIFY ni poll n'est traité, et les tâches light des jobs créés ensuite restent `Submitted`, même sans lien avec le job grille.

### Attendu
Les dispatchs grille et light sont indépendants (aucun `model_job` commun) : un dispatch bloqué ne bloque pas l'autre. Le comportement de la boucle grille ne change pas : tant que l'agent est injoignable, l'erreur est journalisée à chaque tentative.

### Code (`JobListenerService`)
Une boucle par dispatcher, chacune avec sa connexion LISTEN et son poll :
```csharp
protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
    Task.WhenAll(
        RunDispatchLoopAsync(lightDispatcher.TryDispatchAllPendingAsync, stoppingToken),
        RunDispatchLoopAsync(gridDispatcher.TryDispatchAllPendingAsync, stoppingToken));

private async Task RunDispatchLoopAsync(Func<Task> dispatch, CancellationToken stoppingToken)
{
    // Initial dispatch on startup: pick up any jobs submitted while the Scheduler was down
    await dispatch();

    while (!stoppingToken.IsCancellationRequested)
    {
        try
        {
            await ListenLoopAsync(dispatch, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            break;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[JobListener] LISTEN connection lost — reconnecting in 5s");
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
```
`ListenLoopAsync` reçoit `Func<Task> dispatch` ; connexion, LISTEN et log inchangés ; la boucle devient :
```csharp
while (!ct.IsCancellationRequested)
{
    await conn.WaitAsync(TimeSpan.FromSeconds(_pollIntervalSeconds), ct);
    await dispatch();
}
```
Chaque dispatcher garde son `SemaphoreSlim`. Le scheduler ouvre deux connexions LISTEN au lieu d'une.

### Test (manuel)
Agent HpcLite arrêté, scheduler et TaskFlow lancés, un job grille en attente ; créer ensuite un nouveau job avec une tâche light : l'erreur « Agent unreachable » est journalisée en boucle et la tâche light du nouveau job passe à `Running` puis `Finished`.

---

## SETTINGS — Configuration par environnement, valeurs personnelles hors du dépôt

Epic « Configuration par environnement » : SETTINGS, puis LOGS, puis le choix du runner par machine, puis #69.

### Constat
- Chaque développeur modifie des fichiers versionnés (`nlog.config`, appsettings) pour son poste et oublie de les remettre en état avant le merge.
- Aucun mécanisme d'environnement commun : clé maison `LaunchEnvironment` (Agent `Local`, Runner `Test`, API `Local`/`Test`) ; un seul fichier d'environnement (`appsettings.Test.json` de l'API) ; le `DOTNET_ENVIRONMENT = 'Test'` des `.psd1` n'est posé que par `run_all.ps1`. Sur le POC, les composants tournent en `Production`.
- Les fichiers de base contiennent des valeurs propres à une machine (`Runner.ServerId = "<poste>.local-runner-01"` dans TaskFlow.Runner).

### Attendu
Deux environnements : **Development** (poste local) et **Int** (intégration / POC). Quatre niveaux, chacun avec un rôle fixe :

| Niveau | Contenu | Versionné |
|---|---|---|
| `nlog.config` | Structure des logs ; le dossier est lu dans la configuration. Jamais modifié pour un usage local. | oui |
| `appsettings.json` | Valeurs communes à tous les environnements, sans nom de machine ni d'utilisateur | oui |
| `appsettings.Development.json` / `appsettings.Int.json` | Valeurs propres à un environnement | oui |
| user-secrets | Valeurs propres au développeur ou secrètes (chaîne de connexion) ; facultatif | non |

Un développeur n'a aucun fichier du dépôt à modifier pour son poste.

### Code

**1. `.csproj` des 5 projets : un identifiant user-secrets partagé**
Le scheduler a déjà un `UserSecretsId` (GUID) : on le garde et on le reprend tel quel dans les 4 autres projets. Un projet n'a qu'un `UserSecretsId` ; plusieurs projets peuvent partager le même. Une valeur commune (la chaîne de connexion, par exemple) s'enregistre alors une seule fois pour les cinq.
```xml
<PropertyGroup>
  <UserSecretsId><GUID du UserSecretsId du scheduler></UserSecretsId>
</PropertyGroup>
```
Si un projet a déjà un autre `UserSecretsId`, le remplacer par celui du scheduler.

**2. `Properties/launchSettings.json` des 5 projets : environnement du debug VS**
```json
"environmentVariables": {
  "DOTNET_ENVIRONMENT": "Development",
  "ASPNETCORE_ENVIRONMENT": "Development"
}
```

**3. Construction de la configuration, par composant**
Scheduler et Agent : rien à faire, `WebApplication.CreateBuilder` charge déjà `appsettings.json`, `appsettings.{Environnement}.json`, les user-secrets (en `Development`), les variables d'environnement et les arguments.

Runner HpcLite, `Program.cs` : la configuration est construite à la main et ne lit pas le fichier d'environnement. Ajouter la ligne `appsettings.{environmentName}.json` :
```csharp
var environmentName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environments.Production;
var configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: false)
    .AddJsonFile($"appsettings.{environmentName}.json", optional: true)
    .AddEnvironmentVariables()
    .AddUserSecrets<Program>(optional: true)
    .Build();
```

API, `Program.cs` : supprimer
```csharp
builder.Configuration.AddJsonFile("appsettings.json", optional: false);
```
`CreateBuilder` charge déjà ce fichier ; ajouté une seconde fois, en dernier, il écrase `appsettings.{Environnement}.json`, les user-secrets et les variables d'environnement.

TaskFlow.Runner, `Program.cs` : supprimer le bloc `.ConfigureAppConfiguration(cfg => …)`. `Host.CreateDefaultBuilder` charge déjà les mêmes sources ; le bloc les ajoute une seconde fois.

**4. TaskFlow.Runner, `appsettings.json`** : `"ServerId": ""`. Le `Program.cs` utilise alors `Environment.MachineName`. Une valeur renseignée reste possible pour forcer un identifiant.

**5. Fichiers d'environnement**
- API : `appsettings.Test.json` est renommé `appsettings.Int.json` (valeurs du POC). Les valeurs propres au poste quittent `appsettings.json` pour `appsettings.Development.json`.
- Agent, `appsettings.Development.json` : retirer le `Logging`, qui répète le fichier de base (le fichier garde `Logs.Directory`, voir LOGS).
- Scheduler, `appsettings.json` : `"CallbackUrl": "http://localhost:5100/taskflow/taskState"` (`https` → `http` : Kestrel n'écoute qu'en `http` sur 5100).

**6. `devops/config/*.psd1`**
```powershell
# dev.psd1
DOTNET_ENVIRONMENT     = 'Development'
ASPNETCORE_ENVIRONMENT = 'Development'
# int.psd1
DOTNET_ENVIRONMENT     = 'Int'
ASPNETCORE_ENVIRONMENT = 'Int'
```

**7. Machine POC : une fois, en administrateur**
```powershell
[Environment]::SetEnvironmentVariable('DOTNET_ENVIRONMENT', 'Int', 'Machine')
[Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', 'Int', 'Machine')
# puis redémarrer la machine
```
Les services Windows gardent l'environnement lu au démarrage de Windows : une variable système ajoutée ensuite n'est vue qu'après redémarrage de la machine ; redémarrer un service ou le site IIS ne suffit pas (à confirmer sur le POC). Le runner en hérite par l'agent.
Sous Linux : `Environment=DOTNET_ENVIRONMENT=Int` dans l'unité systemd.

### Test (manuel)
1. Poste de dev, profil VS : chaque composant démarre en `Development` et lit ses user-secrets ; `git status` ne montre aucune modification.
2. Un autre développeur, avec ses user-secrets habituels (chaîne de connexion), récupère la branche : aucun fichier versionné n'est à modifier pour démarrer. TaskFlow.Runner s'identifie en `<machine>-<suffixe>`.
3. POC : variable posée, machine redémarrée, chaque composant lit `appsettings.Int.json`.

---

## LOGS — Chemin des logs NLog lu dans l'appsettings

### Constat
- Les 5 `nlog.config` (Agent, Runner HpcLite, Scheduler, TaskFlow.Runner, API) ont la même structure et fixent le chemin des logs en dur, vers un partage qui inclut l'environnement et l'utilisateur (`…/logs/dev/lcl/<utilisateur>/<composant>-${shortdate}.log`).
- Les archives sont dans `${basedir}/logs/archive`, ailleurs que les logs. Celle du scheduler s'appelle `agent-{#}.log` (copier-coller de l'agent).
- Les 5 fichiers écrivent dans l'EventLog avec la source « HpcLite Agent ».
- Aucun script de déploiement ne pose `DOTNET_ENVIRONMENT` : sur le POC, les composants tournent en `Production` et ne lisent que `appsettings.json`.

### Attendu
- Le dossier des logs est le paramètre `Logs.Directory` (voir SETTINGS pour les niveaux de configuration) :
  - `appsettings.Development.json` : `C:\ProgramData\Styx\logs`, le même dossier pour tous les développeurs ; aucune commande à lancer sur le poste ;
  - `appsettings.Int.json` : POC aujourd'hui, int ensuite ;
  - `appsettings.json` : pas de `Logs.Directory` ; la production fixera le sien, le repli s'applique en attendant.
- Clé absente : les logs vont dans `C:\ProgramData\Styx\logs` (`${specialfolder:folder=CommonApplicationData}`), le même dossier qu’en `Development`, jamais dans `${basedir}` (`bin\`, vidé à chaque recompilation).
- Logs et archives sont dans le même dossier ; chaque composant écrit sous son propre nom.
- Une seule source EventLog pour les 5 composants : « Styx Backend ».

### Code

**appsettings.Development.json** (5 projets)
```json
"Logs": { "Directory": "C:\\ProgramData\\Styx\\logs" }
```

**appsettings.Int.json** (5 projets)
```json
"Logs": { "Directory": "<dossier des logs du POC>" }
```

**nlog.config des 5 composants** (exemple du scheduler)
```xml
fileName="${configsetting:item=Logs.Directory:default=${specialfolder:folder=CommonApplicationData}/Styx/logs}/scheduler-${shortdate}.log"
archiveFileName="${configsetting:item=Logs.Directory:default=${specialfolder:folder=CommonApplicationData}/Styx/logs}/archive/scheduler-{#}.log"
```
```xml
<target xsi:type="EventLog" name="eventlog" source="Styx Backend" log="Application" … />
```

| Projet | Préfixe (logs et archives) |
|---|---|
| HpcLite.Agent | `agent` |
| HpcLite.Runner | `runner` |
| HpcLite.Scheduler | `scheduler` |
| TaskFlow.Runner | `taskflow` |
| Front.WebApi | `api` |

Le séparateur de clé de `${configsetting}` est le point (`Logs.Directory`), pas `:`.

**Program.cs** : NLog reçoit la configuration avant de lire `nlog.config`, sinon `${configsetting}` renvoie une valeur vide et les logs partent dans le dossier de repli. Aujourd'hui, dans les 5 projets, le logger est créé avant la configuration.
- **Scheduler, Agent, API** : sortir `WebApplication.CreateBuilder(args)` du `try` et créer le logger juste après ; le `catch` garde ainsi l'accès au logger. L'API garde `Path.Combine(AppContext.BaseDirectory, "nlog.config")`.
```csharp
var builder = WebApplication.CreateBuilder(args);

var logger = LogManager.Setup()
    .SetupExtensions(e => e.RegisterConfigSettings(builder.Configuration))
    .LoadConfigurationFromFile("nlog.config")
    .GetCurrentClassLogger();

try
{
    logger.Info("HpcLite Scheduler démarrage...");
    // … suite inchangée, sans la ligne var builder = …
```
- **Runner HpcLite** : construire `configuration` (voir SETTINGS, point 3) avant le logger et hors du `try` ; supprimer le bloc « 2. Charger la configuration » du `try`.
```csharp
var environmentName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environments.Production;
var configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: false)
    .AddJsonFile($"appsettings.{environmentName}.json", optional: true)
    .AddEnvironmentVariables()
    .AddUserSecrets<Program>(optional: true)
    .Build();

var logger = LogManager.Setup()
    .SetupExtensions(e => e.RegisterConfigSettings(configuration))
    .LoadConfigurationFromFile("nlog.config")
    .GetCurrentClassLogger();

try
{
    // … suite inchangée, sans le bloc « 2. Charger la configuration »
```
- **TaskFlow.Runner** : avec `Host.CreateDefaultBuilder`, la configuration n'existe qu'à `Build()` ; NLog ne peut pas la recevoir avant, et tout ce qui est écrit avant (y compris le `Fatal` d'une erreur dans `ConfigureServices`) part dans le dossier de repli. Passer à `Host.CreateApplicationBuilder` (projet `net8.0`, SDK Worker), dont la configuration existe dès la création du builder : même schéma que Scheduler, Agent et API.
```csharp
DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = Host.CreateApplicationBuilder(args);

var logger = LogManager.Setup()
    .SetupExtensions(e => e.RegisterConfigSettings(builder.Configuration))
    .LoadConfigurationFromFile("nlog.config")
    .GetCurrentClassLogger();

try
{
    logger.Info("TaskFlow Runner starts...");

    builder.Services.AddWindowsService();
    builder.Services.AddSystemd();

    // Contenu actuel de ConfigureServices, avec
    // ctx.Configuration → builder.Configuration et services → builder.Services
    var clientOptions = builder.Configuration
        .GetSection(RunnerOptions.Section)
        .Get<RunnerOptions>() ?? new RunnerOptions();
    // … ServerId, connectionString, TaskFlowOptions, repository, exécuteurs, workers

    builder.Logging.ClearProviders();
    builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
    builder.Logging.AddNLogWeb();   // nlog.config est déjà chargé au-dessus

    var host = builder.Build();
    await host.RunAsync();
}
catch (Exception ex)
{
    logger.Fatal(ex, "Unexpected Runner shutdown.");
    throw;
}
finally
{
    LogManager.Shutdown();
}
```
`nlog.config` n'est plus chargé qu'une fois. `CreateApplicationBuilder` charge les mêmes sources que `CreateDefaultBuilder` (appsettings, fichier d'environnement, user-secrets en `Development`, variables d'environnement, arguments). Le contenu de `ConfigureServices` est repris tel quel.

Une erreur survenue avant la création du logger (appsettings absent ou invalide) n'est pas écrite dans le fichier de log ; elle reste visible en console et dans le journal .NET.

**Service Windows et systemd** (Scheduler, Agent, TaskFlow.Runner) : la cible à moyen terme est Linux. `UseSystemd()` / `AddSystemd()` est ajouté dès maintenant à côté de `UseWindowsService()` / `AddWindowsService()` (l'API, hébergée par IIS, n'a ni l'un ni l'autre) :
- Scheduler et Agent : `builder.Host.UseSystemd();` juste après `builder.Host.UseWindowsService(...)` ;
- TaskFlow.Runner : `builder.Services.AddSystemd();` juste après `builder.Services.AddWindowsService();` (déjà dans le code ci-dessus).

Chacun est sans effet hors de son système ; en console ou en debug VS, l'application garde le comportement console. Package à ajouter au `.csproj` de ces trois projets, dans la même version que `Microsoft.Extensions.Hosting.WindowsServices` (sinon CS1929 : le compilateur trouve l'extension Kestrel `UseSystemd(KestrelServerOptions)`) :
```xml
<PackageReference Include="Microsoft.Extensions.Hosting.Systemd" Version="8.0.1" />
```
Dans TaskFlow.Runner, supprimer les commentaires de bascule devenus inutiles (`Program.cs` : bloc « Pour déployer en Windows Service, remplacer UseConsoleLifetime()… », `//.UseConsoleLifetime()` ; `.csproj` : « Décommenter pour déploiement en Windows Service »).

### Spécialisation par environnement
Chaque composant a ses propres fichiers d'environnement, chargés après `appsettings.json` selon `DOTNET_ENVIRONMENT` (et `ASPNETCORE_ENVIRONMENT` pour l'API) :

| Fichier | Environnement | `Logs.Directory` |
|---|---|---|
| `appsettings.json` | tous | absent (repli de `nlog.config`) |
| `appsettings.Development.json` | poste de dev | `C:\ProgramData\Styx\logs` |
| `appsettings.Int.json` | POC aujourd'hui, int ensuite | dossier des logs de la machine |

- La valeur d'un fichier d'environnement l'emporte sur `appsettings.json` ; aucun fichier versionné n'est modifié pour un usage local.
- Chaque composant lit son propre fichier : un composant peut écrire ailleurs que les autres en changeant sa seule valeur (vérifié sur le poste de dev pour les 5 composants).

### Déploiement
- `DOTNET_ENVIRONMENT` / `ASPNETCORE_ENVIRONMENT` : voir SETTINGS, point 7.
- Sur chaque machine, une fois, en administrateur : enregistrer la source EventLog.
```powershell
[System.Diagnostics.EventLog]::CreateEventSource('Styx Backend', 'Application')
```

### Linux (moyen terme, sans code dans ce ticket)
- La cible NLog `EventLog` (source « Styx Backend ») n'existe que sous Windows : la retirer ou la rendre conditionnelle. journald récupère la console d'un service systemd.
- `${specialfolder:folder=CommonApplicationData}` vaut `/usr/share`, en général non accessible en écriture à un service : `Logs.Directory` est obligatoire dans `appsettings.Int.json` sur une machine Linux.
- Variable d'environnement : `Environment=DOTNET_ENVIRONMENT=Int` dans l'unité systemd (SETTINGS, point 7).
- API : plus d'IIS ; elle tournera sur Kestrel, derrière un proxy inverse, en service systemd, et aura alors besoin de `UseSystemd()` et de ses propres `Kestrel:Endpoints`.

### À vérifier à l'implémentation
- TaskFlow.Runner : code non testé, notamment `AddNLogWeb()` sans argument (il doit reprendre la configuration NLog déjà chargée).
- POC : l'API sous IIS (identité de son pool d'applications) peut créer son fichier dans `C:\ProgramData\Styx\logs` quand un service a créé le dossier avant elle. Sinon, donner les droits au déploiement.

### Test (manuel)
1. Poste de dev (`Development`), sans aucun réglage : chaque composant écrit dans `C:\ProgramData\Styx\logs` sous son propre nom ; `git status` ne montre aucune modification.
2. Clé retirée : les logs vont dans `C:\ProgramData\Styx\logs`.
3. Le lendemain (ou après un changement de date) : l'archive est dans `<dossier des logs>/archive`, avec le nom du composant.
4. POC (`Int`) : variable posée et machine redémarrée, chaque composant écrit dans le dossier de son `appsettings.Int.json`.
5. Une erreur provoquée apparaît dans l'Observateur d'événements, journal Application, source « Styx Backend ».


### Déploiement local du runner : `C:\ProgramData\Styx\apps`
L'agent lance le runner depuis le dossier enregistré en base. Seul le runner a besoin d'une copie locale : son `.csproj` copie ses binaires après chaque build VS (cible `CopyRunnerToRunFolder`). La destination passe de `.run\hpclite\runner` (dans le dépôt) à `C:\ProgramData\Styx\apps\hpclite\runner`, identique sur tous les postes.
- `.csproj` du runner :
```xml
<RunnerRunDirectory>$(ProgramData)\Styx\apps\hpclite\runner\</RunnerRunDirectory>
```
```xml
<Copy SourceFiles="@(RunnerOutputFiles)" DestinationFiles="@(RunnerOutputFiles->'$(RunnerRunDirectory)%(RecursiveDir)%(Filename)%(Extension)')" SkipUnchangedFiles="true" ContinueOnError="true" />
```
  `ContinueOnError` : un runner en cours d'exécution verrouille son exe ; la copie échoue alors en avertissement au lieu de bloquer le build.
- En base : le dossier du runner enregistré pour le poste de dev (script SQL de déclaration des runners) devient `C:\ProgramData\Styx\apps\hpclite\runner`. L'agent lance ainsi toujours la dernière version compilée.
- Une fois : supprimer `.run\hpclite\runner` dans le dépôt et l'ancien dossier de publication locale du runner.
- ProgramData sert d'ordinaire aux données plutôt qu'aux exécutables ; ce dossier ne concerne que le poste de dev.

Test : après un build, `C:\ProgramData\Styx\apps\hpclite\runner` contient l'exe à jour ; un job grid lancé par l'agent produit `runner-…` dans le dossier des logs.

---

## RUNNER-MACHINE (non prioritaire) — Le scheduler ne choisit que les runners de sa machine ; l'agent ne masque plus un exe introuvable

Lié à #69. Ticket GitLab à créer.

### Constat
- `GridJobDispatchService.TryClaimOneAsync` prend le premier runner `idle` de `scheduler.runners`, sans vérifier qu'il se trouve sur la machine du scheduler. Quand plusieurs environnements partagent la même base (poste de dev et POC, par exemple), un scheduler peut prendre le runner d'une autre machine.
- Pour compenser, `AgentController.Run` répond `Accepted()` sans rien lancer quand l'exe est introuvable et que `AgentSettings.LaunchEnvironment` vaut `"Local"`. Le scheduler croit alors le runner démarré : le `model_job` reste attribué à un runner qui ne tourne pas, sans aucune erreur visible.

### Attendu
- Le scheduler ne choisit que des runners dont le `host` désigne sa propre machine.
- Un exe introuvable est une erreur : l'agent échoue, le scheduler fait son rollback et journalise l'erreur.
- `LaunchEnvironment` disparaît de l'agent.

### Code

**Scheduler** — `GridJobDispatchService.TryClaimOneAsync`, étape 2 (choix du runner) :
```sql
SELECT id, name, host, exe_path
FROM scheduler.runners
WHERE status = 'idle'
  AND lower(split_part(host, '.', 1)) = lower(@machineName)
ORDER BY id ASC
LIMIT 1
FOR UPDATE SKIP LOCKED
```
`@machineName` = `Environment.MachineName`. La comparaison porte sur le nom court et ignore la casse : elle fonctionne que le script de déclaration ait saisi un nom court ou un nom complet (FQDN).

**Agent**
- `AgentController.Run` : supprimer `if ("Local".Equals(_settings.LaunchEnvironment)) return Accepted();`. La `FileNotFoundException` existante s'applique.
- `AgentSettings` : supprimer `LaunchEnvironment`.
- `appsettings.json` : supprimer `"AgentSettings": { "LaunchEnvironment": "Local" }`.

### Test (manuel)
1. Un seul runner `idle`, déclaré sur une autre machine que le scheduler : le job reste en attente, aucun runner n'est pris.
2. Runner déclaré sur la machine du scheduler : il est pris et lancé normalement.
3. Runner de la machine avec un `exe_path` invalide : l'agent échoue, le scheduler journalise « Agent unreachable … rolling back », le `model_job` et le runner reviennent à leur état initial.

---

## LIMITE (backlog) — Nombre maximal de remises en file d'un run

### Constat

Après le BUG, une erreur système remet le run en file. Si elle persiste (partage réseau durablement inaccessible, par exemple), le run est redistribué indéfiniment et occupe les runners.

### Attendu

- Compteur de remises en file sur le `model_job` (colonne `requeue_count`, 0 par défaut), incrémenté par `RequeueRunningDataJobsAsync`.
- Au-delà d'un maximum configurable (`RunnerSettings:MaxRequeueCount`), le run passe à `Failed` au lieu d'être remis en file.
- Le compteur et la raison de l'échec sont journalisés.

### Critères d'acceptation

- [ ] Après N remises en file, le run passe à `Failed`.
- [ ] Un run repris avec succès n'est pas affecté.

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

Les paramètres techniques sont déjà enregistrés en base dans le POC (`model_job_xgrid_settings`). Reste la partie XCat.

Les colonnes `binaries_*` existantes sont conservées : elles indiquent quel exe sera lancé. Les zips servent à envoyer la dernière version des exes si nécessaire. Ce sont deux informations distinctes (confirmé par l'équipe modèle).

### Base : colonnes à créer
```sql
ALTER TABLE public.model_job_xgrid_settings
  ADD COLUMN IF NOT EXISTS model_zip      character varying(500) COLLATE pg_catalog."default",
  ADD COLUMN IF NOT EXISTS aggregator_zip character varying(500) COLLATE pg_catalog."default";
```
Colonnes nullables : les lignes existantes n'ont pas de valeur.

### Code (API)
Les chemins sont calculés à la préparation du job, au même endroit que les SessionType, avec les mêmes données d'entrée. L'API ne vérifie pas que les zips existent : c'est le runner qui le fait (T3).

**Constantes** : `CommonFiles.ModelZip = "omenmodel.zip"` et `CommonFiles.AggregatorZip = "aggregator.zip"`.

**Lecture de `aggregatorPath`** (avancée depuis XCat T1)
- `IFileManager.ReadAggregatorPath(string configXmlPath)` : reprend le code privé de `XGridSessionTypeBuilder`.
- `XGridSessionTypeBuilder` : `BuildAggregationSessionTypeFromAggregatorPath(aggregatorPath, aggregatorRootPath, aggregBinary)` rendue publique ; `BuildAggregationSessionType(configXmlPath, …)` et `ReadAggregatorPath` supprimées.

**`AbsJobDependenciesBuilder.ConfigureXGrid`**
- `fileManager.FileExists(BaseWorkFolders.ConfigXmlPath)` (même erreur qu'aujourd'hui), puis `aggregatorPath = fileManager.ReadAggregatorPath(BaseWorkFolders.ConfigXmlPath)`, lu une seule fois ;
- SessionType d'agrégation calculé à partir de `aggregatorPath` ;
- `ModelZip = Path.Combine(BaseWorkFolders.OmenLaunchFolder, CommonFiles.ModelZip)` (`OmenLaunchFolder` : dossier des nouveaux exes poussés vers la grille, renseigné pour toutes les familles) ;
- `AggregatorZip = Path.Combine(Path.GetDirectoryName(aggregatorPath)!, CommonFiles.AggregatorZip)` ;
- `XGridSettingsFromJob` : nouvelles propriétés `required` `ModelZip` et `AggregatorZip`.

**`TechnicalSettings` / `SettingsBuilder`** (`Styx.Domain.HpcLite.Model`)
- `TechnicalSettings` : nouvelle propriété `Packages` de type `PackagesConfig` (`ModelZip`, `AggregatorZip`).
- `Build(id, modelJobId, runSessionType, aggregSessionType, modelZip, aggregatorZip)` ; `BuildPackages(modelZip, aggregatorZip)` sans valeur par défaut.
- `BuildDefault` supprimé.

**`JobOrchestrator.SubmitJobAsync`** (étape 4) : appel direct à `Build` avec `job.XGridSettings`. Supprimer la branche `applinx.UseDefaultSessionTypes()`, ainsi que `UseDefaultSessionTypes`, `GetDefaultRunSessionType` et `GetDefaultAggSessionType` dans `IApplinxProperties`, et leurs clés de configuration.

**`XgridSettingsRepository`** : ajout des deux colonnes dans l'insertion, l'upsert et la lecture (`Map(row)`).

### Test (manuel)
Lancer un run, puis exécuter `SELECT model_zip, aggregator_zip FROM model_job_xgrid_settings WHERE model_job_id = …` : les deux chemins attendus sont présents.

## TS3 — Le runner lit ses paramètres techniques en base

Préalables : TS1 et TS2. Le runner référence `Styx.Infrastructure`.

### Où
`Program.cs` du runner, **avant `.Build()`** : les `JobContext` RUN et AGG sont enregistrés dans `ConfigureServices` à partir de ces paramètres. Le conteneur n'existe pas encore : le repository est instancié à la main, avec la même `connectionString` que celle passée ensuite à `SqlConnectionFactory`.

```csharp
// 2 bis. Paramètres techniques lus en base (TS3) — avant la construction du host
var technicalSettings = await LoadTechnicalSettingsAsync(connectionString, inputs.JobSettings.MainJob.Id);
```

```csharp
static async Task<TechnicalSettings> LoadTechnicalSettingsAsync(string connectionString, long modelJobId)
{
    var settingsRepository = new XgridSettingsRepository(
        new Styx.Infrastructure.Factories.SqlConnectionFactory(connectionString));

    var settings = await settingsRepository.GetByModelJobIdAsync(modelJobId);
    if (settings is not null)
        return settings;

    var modelJobRepository = new ModelJobStateRepository(new SqlConnectionFactory(connectionString));
    await modelJobRepository.FailDataJobsAsync(modelJobId);
    throw new RunFailedException($"Technical settings not found for model_job={modelJobId}");
}
```

### Remplacements de `inputs.TechnicalSettings`
- `JobContext` RUN : `technicalSettings.MetadataRun.ToSessionMetaData(...)` ;
- `JobContext` AGG : `technicalSettings.MetadataAgg.ToSessionMetaData(...)` ;
- `omenBinary = technicalSettings.Binaries.OmenBinary` ; `aggregBinary = technicalSettings.Binaries.AggregBinary` ;
- `ConcurrentStorageAndRun` : remplacer la lecture à la racine de `SchedulerRequest` (toujours `false`) par `technicalSettings.ConcurrentStorageAndRun` ; sans effet tant que XGrid n'a pas implémenté le mode concurrent ;
- supprimer la ligne commentée `XGridContext(inputs.TechnicalSettings.SgConnect)` (reste de TS1).

`technicalSettings.Packages` n'est pas encore utilisé : il sert à XCat T3.

### Ligne absente
L'erreur survient avant le `try` et avant l'enregistrement du runner : ni le `catch (RunFailedException)` (BUG) ni le `finally` ne s'appliquent. Les data_jobs sont encore `Queued` avec `runner_id` NULL ; une simple exception ferait relancer le run sans fin par le scheduler. Le helper passe donc lui-même les data_jobs à `Failed` avant de lever l'exception.

### À vérifier à l'implémentation
- Nom et retour de la méthode de lecture de `XgridSettingsRepository` (supposé : `GetByModelJobIdAsync`, `null` si absente).
- Deux `SqlConnectionFactory` (`Styx.Infrastructure.Factories` et HpcLite) : alias `using` si nécessaire.

### Test (manuel)
- Run normal : les `JobContext` et les binaires viennent de la base (modifier une valeur en base et la retrouver dans les journaux du runner).
- Ligne supprimée en base : les data_jobs passent à `Failed`, le runner s'arrête avec le message explicite, le run n'est pas relancé.

## TS4 — Retirer `TechnicalSettings` de `settings.json`

- Préalable : TS3 déployé sur toutes les machines.
- L'API n'écrit plus la section ; `SettingsFile` perd sa propriété `TechnicalSettings` et les classes qui ne servaient qu'à elle sont supprimées.
- Fin : le `settings.json` ne contient plus que `JobSettings`.

---

## XCat T1 — Déplacer le calcul des paramètres de packages dans XGC

| Depuis | Vers |
|---|---|
| `Styx.Infrastructure/Builders/XGridPackageSettingsBuilder.cs` | `XGC/Naming/XGridPackageSettingsBuilder.cs` (namespace `…XGridCatalog.Naming`) |

Préalable : TS2. Ce ticket se limite au déplacement de la classe ; mettre à jour les `using` des appelants (`AbsJobDependenciesBuilder.ConfigureXGrid`).
- Tests :
  - `BuildRunSessionType` par famille de job ; `BuildModelZipFile` (fonctions pures) ;
  - `BuildAggregatorSessionType` et `BuildAggregatorZipFile` lisent le `config.xml` (`XDocument.Load`) : tests avec un `config.xml` temporaire. Cas : `dotnetcore8.0\v3.0.0\OmenAggregatorLaunch.exe`, `framework4.7.2\V1.0.5.2\OmenAggregatorLaunch.exe` ; erreurs : `aggregatorPath` absent, hors racine, ne se termine pas par `AggregBinary`, version vide.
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
- Région « 1 bis) Packages », entre « Data Initialization » et « Storage », si `XCat:Enabled` vaut `true` : `RunPackagesFactory.Create(MetadataRun.SessionType, Packages.ModelZip, MetadataAgg.SessionType, Packages.AggregatorZip)` à partir des `TechnicalSettings` lus en base (TS3), puis `PackagePublisher.PublishAsync(modelJobId, packages, ct)`.
- Zip ou paramètre manquant (`FileNotFoundException`, `ArgumentException`) : relancé en `RunFailedException`, le run passe à `Failed`. Erreur XGrid ou base : erreur système, le run est remis en file (BUG).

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
