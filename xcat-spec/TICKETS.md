# XCat — Déploiement des binaires OMEN sur XGrid et Symphony

Réécriture des tickets XCat-1 à XCat-5 (epic Jira MCA-550) en 4 tickets.

## Décisions validées

- Un nouveau déploiement écrase le package existant sur XGrid (accord du métier). Pas de suffixe de hash dans le SessionType.
- Le catalogue sert uniquement à ne pas renvoyer un binaire inchangé.
- Hypothèse : l'équipe modèle republie toujours dans le même dossier en écrasant ; un ancien zip ne revient jamais à l'identique.
- Le déploiement a lieu dans le flux de soumission, avant l'envoi du job à XGrid. S'il échoue, le run passe en échec et aucun job n'est envoyé.
- Deux tables : `package_catalog` (binaires connus) et `package_deployment` (un succès par plateforme).
- Concurrence : sécurité conservée, même si le cas ne doit pas se produire (une seule personne de l'équipe modèle teste après chaque publication).
- Ordre de livraison : T1, T2, T4 avec XGrid seul, puis T3 (pas d'évolution Symphony avant 3 semaines).
- Niveau de détail : règles, contrats et cas de test, sans implémentation complète.

## Code

```
xcat-spec/
├── database/001_xcat_packages.sql                 T4
├── src/Styx.Infrastructure.XGridCatalog/
│   ├── XCatOptions.cs                             T1, T2
│   ├── XCatServiceCollectionExtensions.cs         T4 (enregistrement)
│   ├── Packages/                                  T1
│   │   ├── JobActivity.cs, PackageHash.cs, RunPackageResolver.cs
│   │   └── PackageDefinition.cs, PackageType.cs, RunPackages.cs, PackageException.cs
│   ├── Interfaces/                                T2, T4
│   │   └── IPackageDeployer.cs, IPackageCatalog.cs
│   ├── Deployment/                                T2
│   │   └── XGridPackageDeployer.cs, PackageDeploymentException.cs
│   ├── Catalog/                                   T4
│   │   └── PackageCatalogRepository.cs, ModelJobPackages.cs
│   └── Publishing/PackagePublisher.cs             T4
└── tests/Styx.Infrastructure.XGridCatalog.Tests/
    ├── PackageHashTests.cs, RunPackageResolverTests.cs      T1
    ├── XGridPackageDeployerTests.cs                         T2
    └── PackagePublisherTests.cs                             T4
└── tests/Styx.Infrastructure.XGridCatalog.IntegrationTests/
    └── PackageCatalogRepositoryTests.cs                     T4 (intégration, hors build)
```

- Stack : .NET 8, Dapper, Npgsql ; tests NUnit, NSubstitute, `System.IO.Abstractions.TestingHelpers`.
- Les tests unitaires utilisent des chemins Windows : à exécuter sous Windows.
- `Styx.Infrastructure.XGridCatalog.Tests` (tests mockés) fait partie du build : tous ses tests tournent et le build échoue si l'un d'eux échoue.
- `Styx.Infrastructure.XGridCatalog.IntegrationTests` est exclu de la solution buildée (la machine de build n'a pas accès à la base) et se lance à la main sur une machine qui y a accès : base PostgreSQL jetable, chaîne de connexion dans `XCAT_TEST_DB` (base vidée à chaque test). Sans cette variable, les tests échouent avec un message explicite.
- Code non compilé lors de sa rédaction (NuGet inaccessible depuis l'environnement de rédaction) : première étape du développeur, `dotnet build` puis `dotnet test`.

## Points à adapter au code existant

- Le « répertoire du modèle » est le dossier qui contient `OmenLaunch` (par exemple `2026.04.01_xgrid_opti_stream`).
- Le nom de l'agrégateur est construit à partir du dossier parent de l'exe, au lieu de retirer `AggregBinary` (`usersettings.json`). Résultat identique, plus simple ; écart à la spec.

---

## T1 — Nom et empreinte des packages d'un run

**Objectif.** À partir du type de job et du dossier modèle sélectionné, produire les deux packages du run : nom, type, chemin du zip, empreinte. Calculs uniquement : ni base de données, ni appel réseau.

**Règles**
- Nom du modèle = `{activité}_{nom du dossier modèle}`.
  - Activités : Omen savings → `savings` ; Omen non life → `nonlife` ; Omen risk life → `risklife` ; Omen tdr → `tdr` ; Omen risk life kp → `risklife_kp` ; Omen savings brd → `savings_brd`.
  - Le type de job s'appuie sur sa représentation existante dans Styx, pas sur un libellé affiché.
- Zip du modèle = `{dossier modèle}\OmenLaunch\bin\publish\omenmodel.zip`.
- Agrégateur :
  - `aggregatorPath` est lu dans le `config.xml` du dossier modèle ;
  - ce chemin doit commencer par `AggregatorRootPath` (configuration), sans tenir compte de la casse ; sinon erreur ;
  - nom = `aggregator_` + chemin relatif du dossier parent de l'exe, `\` remplacé par `_` ;
  - zip = `aggregator.zip` dans ce même dossier.
- SessionType = nom du package.
- Empreinte = SHA256 du zip, en hexadécimal minuscule.

**Sortie.** Un résultat typé `RunPackages(Model, Aggregator)`, pas une liste.

**Exemples**

| Entrée | Résultat attendu |
|---|---|
| Omen savings, dossier `2026.04.01_init` | `savings_2026.04.01_init` |
| `<racine>\dotnetcore8.0\v3.0.0\OmenAggregatorLaunch.exe` | `aggregator_dotnetcore8.0_v3.0.0` |

**Erreurs (message explicite pour chacune)**
- type de job non supporté ;
- `omenmodel.zip` absent ;
- `config.xml` absent ou illisible ;
- `aggregatorPath` absent ou vide ;
- chemin hors de la racine ;
- `aggregator.zip` absent ;
- fichier illisible.

**Tests**
- Un test par activité et un test par cas d'erreur.
- Lecture du `config.xml` à partir d'un contenu XML, sans fichier réel.
- Empreinte vérifiée sur un vecteur connu.
- Aucun test ne dépend du système de fichiers réel : abstraction existante dans Styx, sinon `System.IO.Abstractions` (nouvelle dépendance à valider).

**Hors périmètre** : catalogue, déploiement, soumission.

---

## T2 — Déploiement d'un package sur XGrid

**Objectif.** Envoyer un package sur XGrid par son API.

**API** (wiki « DEV - Upload package via API »)
1. `POST {BaseUrl}/api/v1/{Env}/data/deploy/{packageName}?clientId=…&email=…` : zip brut dans le corps, envoyé en flux.
2. `POST {BaseUrl}/api/v1/{Env}/data/packages/link?clientId=…&email=…` : corps `{ packageName, sessionType, services[] }`, uniquement au premier déploiement de ce nom sur XGrid.

**Contrat.** `DeployAsync(package, isFirstDeploymentOfName, ct)`.

**Configuration par environnement** : `BaseUrl`, `Env`, `ClientId`, `Email`, `Services`, `Timeout`.

**Erreurs.** Toute réponse autre que 2xx lève une erreur avec le code et le corps de la réponse ; un timeout aussi.

**À lever avec l'équipe XGrid avant de développer**
1. Contenu de `services[]` pour le modèle et l'agrégateur.
2. `clientId` et `email` : compte technique ou utilisateur ? Authentification ?
3. Appeler `link` sur un nom déjà rattaché provoque-t-il une erreur ?
4. Rôle du paramètre `version`.
5. Taille maximale du zip, timeout conseillé, codes de retour.
6. Écraser un package pendant qu'un run l'utilise casse-t-il ce run ?
7. Caractères autorisés et longueur maximale d'un nom ou d'un SessionType.

**Tests** (faux `HttpMessageHandler`)
- premier déploiement : upload puis rattachement ;
- redéploiement : upload seul ;
- erreur sur l'upload : pas de rattachement ;
- erreur sur le rattachement ;
- timeout.

---

## T3 — Déploiement d'un package sur Symphony (à compléter)

**Objectif.** Même contrat que T2, via les scripts Symphony.

**À obtenir (pas avant fin décembre)**
- quels scripts ;
- lancés comment depuis le serveur Styx, avec quels droits ;
- comment lire le résultat ;
- Symphony écrase-t-il lui aussi un package de même nom ?

---

## T4 — Catalogue, branchement dans la soumission et traçabilité du run

**Objectif.** Dans le flux de soumission, avant l'envoi du job à XGrid, déployer seulement ce qui doit l'être, puis rattacher au run les packages utilisés.

**Base de données** (mécanisme de migration existant de Styx)
- `package_catalog` : `id`, `package_name`, `package_type`, `package_hash`, `source_path`, `created_at` ; `UNIQUE(package_name, package_hash)`.
- `package_deployment` : `id`, `package_id` (clé étrangère), `platform`, `deployed_at` ; `UNIQUE(package_id, platform)`.
- `model_job` : ajout de `model_package_id` et `aggregator_package_id`, nullables (runs existants), avec clés étrangères et index.

**Déroulé**
1. T1 calcule les deux packages.
2. Pour chaque package :
   - enregistrer le binaire dans le catalogue s'il est inconnu, puis relire son id ;
   - pour chaque plateforme active (Azure aujourd'hui, Symphony après T3, toutes deux derrière XGrid), s'il n'existe aucune ligne `package_deployment` pour ce binaire et cette plateforme :
     - déployer le package, avec rattachement si ce nom n'a jamais été déployé sur cette plateforme ;
     - enregistrer la ligne de déploiement.
3. Renseigner les deux ids sur le `model_job`.
4. Envoyer le job à XGrid.

**En cas d'échec à n'importe quelle étape** : le run passe en échec avec un message explicite, aucun job n'est envoyé, aucune ligne de déploiement n'est enregistrée pour la plateforme en échec.

**Concurrence (sécurité)**
- Verrou PostgreSQL par nom de package (`pg_advisory_lock`) autour de la vérification, du déploiement et de l'enregistrement : deux soumissions simultanées du même package ne déploient pas en même temps.
- En complément, les insertions utilisent `ON CONFLICT DO NOTHING` : un run n'échoue jamais sur une contrainte d'unicité.

**Plateformes actives.** Ce sont les déployeurs enregistrés (`XCatServiceCollectionExtensions`) : Azure aujourd'hui, T3 ajoutera Symphony.

**Modifications du code Styx existant**
- `Styx.Domain/Models/ModelJob.cs` : ajouter `public long? ModelPackageId { get; set; }` et `public long? AggregatorPackageId { get; set; }`.
- `Program.cs` : `builder.Services.AddXCat(connStr, builder.Configuration.GetSection("XCat").Get<XCatOptions>()!);` et la section `XCat` dans `appsettings.json` (racine agrégateur, paramètres XGrid).
- Flux de soumission, juste avant l'envoi du job à XGrid :

```csharp
try
{
    RunPackages packages = runPackageResolver.Resolve(jobType, modelFolder);
    await packagePublisher.PublishAsync(modelJob.Id, packages, cancellationToken);
}
catch (Exception ex)
{
    // Run en échec avec un message explicite, le job n'est pas envoyé à XGrid.
    // MarkRunAsFailedAsync : à remplacer par le mécanisme existant de Styx.
    await MarkRunAsFailedAsync(modelJob.Id, ex.Message);
    return;
}
```

**Conventions.** Dapper, connexion, horodatage, migrations : reprendre ce que font les repositories Styx existants.

**Tests**
- Unitaires sur le déroulé, avec des déployeurs factices :
  - binaire inchangé : aucun déploiement ;
  - nouveau binaire, nom déjà connu : upload seul ;
  - nouveau nom : upload puis rattachement ;
  - échec XGrid : run en échec, aucune ligne de déploiement, aucun job envoyé.
- Intégration base de données (projet séparé, lancé à la main) : contraintes, insertion concurrente, verrou, relecture des packages d'un run.
