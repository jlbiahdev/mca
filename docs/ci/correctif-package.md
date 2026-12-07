# Correctif : structure du package Styx.Publish

## Le problème

`download_deploy.ps1` et `deploy.ps1` attendent dans le package un fichier `content\styx_publish.zip`, qui contient à sa racine `api\`, `hpclite\{scheduler, agent, runner}\` et `taskflow\`.

Les scripts de fabrication (`dev/generate_package.ps1` et `int/package.ps1`) plaçaient les dossiers directement dans `tools\` : aucun package produit ainsi n'est déployable.

## La correction

Seule la fabrication change ; `download_deploy.ps1`, `deploy.ps1` et `StyxBuild.psm1` ne bougent pas. Dans les deux scripts :

1. nouvelle fonction `New-ApplicationArchive`, qui zippe le dossier `payload` en `styx_publish.zip` (séparateurs « / ») ;
2. le projet de packaging embarque ce zip dans `content\` au lieu des dossiers dans `tools\` ;
3. nouvelle étape « Création de l'archive applicative » entre la compilation et le packaging, et message final mis à jour ;
4. la solution, les projets publiés (avec leur sous-dossier dans le package), l'identifiant du package et le nom de l'archive sont lus dans `modules/StyxBuild.psm1` (`Get-StyxConfiguration`), au lieu d'être écrits dans le script. Le zip est créé par `New-StyxZip`, du même module.

5. chaque application est produite avec `dotnet publish` au lieu de `dotnet build` : seul `publish` génère le `web.config` de l'API, sans lequel IIS sert le dossier sans lancer l'application (API « en ligne » mais sans aucun journal). Le résultat reste dépendant du runtime .NET du serveur.

Conséquence : pour ajouter ou déplacer un projet à publier, on modifie la liste `PublishedProjects` de `modules/StyxBuild.psm1`, et non plus les scripts de packaging.

`generate_package.ps1` ci-dessous part de la version transcrite le 20/11. Si le fichier a changé depuis, n'appliquer que ces changements.

Les deux scripts sont à enregistrer en **UTF-8 avec BOM**.

## Tester sur un poste de développeur

1. Remplacer `src/scripts/devops/dev/generate_package.ps1` par la version ci-dessous.
2. Depuis `src/scripts/devops/dev`, dans une fenêtre PowerShell :
   ```powershell
   .\generate_package.ps1 -PackageVersion 1.0.0-test
   ```
   Vous devez voir, à la fin : `Contenu : content\styx_publish.zip, avec :` puis les cinq dossiers. Dans l'archive, `api\web.config` doit être présent, et aucun dossier d'application ne doit contenir `coreclr.dll` (sinon un projet est publié en mode autonome).
3. Déployer ce package avec `download_deploy.ps1 -PackageFile <chemin du .nupkg affiché>` (ou `deploy.ps1`) sur la machine de test, comme d'habitude.

   Vous devez voir l'extraction réussir, puis le déploiement des composants demandés.

Une fois ce test réussi, `int/package.ps1` passe par une MR styx-poc (le runner utilise la version livrée avec le code), puis est validé sur le POC : le package publié doit se déployer avec `download_deploy.ps1`.

## dev/generate_package.ps1

````powershell
[CmdletBinding()]
param(
    [Parameter()]
    [ValidateNotNullOrEmpty()]
    [string] $PackageVersion,

    [Parameter()]
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Racine du dépôt, solution et projets publiés : modules\StyxBuild.psm1.
Import-Module (Join-Path $PSScriptRoot '..\modules\StyxBuild.psm1') -Force

# ============================================================
# Configuration
# ============================================================

$PackageOutputDirectory = Join-Path $env:TEMP 'styx_packages'
$WorkDirectory          = Join-Path $env:TEMP 'styx_package_work'
$PayloadDirectory       = Join-Path $WorkDirectory 'payload'
$PackProject            = Join-Path $WorkDirectory 'Styx.Publish.Pack.csproj'


# ============================================================
# Fonctions
# ============================================================

function Assert-Command {
    param(
        [Parameter(Mandatory)]
        [string] $Name
    )

    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "La commande '$Name' est introuvable dans le PATH."
    }
}

function Assert-File {
    param(
        [Parameter(Mandatory)]
        [string] $Path,

        [Parameter(Mandatory)]
        [string] $Label
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Label introuvable : $Path"
    }
}

function Invoke-NativeCommand {
    param(
        [Parameter(Mandatory)]
        [string] $Command,

        [Parameter()]
        [string[]] $Arguments = @(),

        [Parameter()]
        [string] $ErrorMessage = "La commande '$Command' a échoué."
    )

    Write-Host
    Write-Host "> $Command $($Arguments -join ' ')" -ForegroundColor DarkGray

    & $Command @Arguments

    if ($LASTEXITCODE -ne 0) {
        throw "$ErrorMessage Code de sortie : $LASTEXITCODE"
    }
}

function Initialize-Directory {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Recurse -Force
    }

    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

function Build-Project {
    param(
        [Parameter(Mandatory)]
        [string] $Name,

        [Parameter(Mandatory)]
        [string] $Project,

        [Parameter(Mandatory)]
        [string] $OutputDirectory
    )

    Assert-File -Path $Project -Label "Projet $Name"

    New-Item `
        -ItemType Directory `
        -Path $OutputDirectory `
        -Force | Out-Null

    Write-Host
    Write-Host '------------------------------------------------------------'
    Write-Host "Publication : $Name"
    Write-Host "Projet      : $Project"
    Write-Host "Sortie      : $OutputDirectory"
    Write-Host '------------------------------------------------------------'

    # publish, et non build : publish produit ce qu'il faut pour le
    # déploiement, dont le web.config de l'API, sans lequel IIS ne lance
    # pas l'application.
    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'publish'
            $Project
            '--configuration', $Configuration
            '--no-restore'
            '--output', $OutputDirectory
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage "Échec de la publication de $Name."
}

function New-PackProject {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    # PackageVersion est volontairement distinct de Version.
    # La génération des informations d'assembly est désactivée afin
    # qu'une version NuGet telle que 2026.1117.170057 ne soit pas
    # utilisée comme version d'assembly .NET.
    $projectContent = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>

    <PackageId>$PackageId</PackageId>
    <PackageVersion>$PackageVersion</PackageVersion>

    <Authors>STYX</Authors>
    <Company>STYX</Company>
    <Description>Binaires issus du build des applications backend STYX.</Description>

    <PackageRequireLicenseAcceptance>false</PackageRequireLicenseAcceptance>
    <IsPackable>true</IsPackable>

    <IncludeBuildOutput>false</IncludeBuildOutput>
    <SuppressDependenciesWhenPacking>true</SuppressDependenciesWhenPacking>
    <EnableDefaultItems>false</EnableDefaultItems>

    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>

    <NoWarn>NU5100</NoWarn>
  </PropertyGroup>

  <ItemGroup>
    <None
      Include="$ApplicationArchiveName"
      Pack="true"
      PackagePath="content\" />
  </ItemGroup>
</Project>
"@

    Set-Content `
        -LiteralPath $Path `
        -Value $projectContent `
        -Encoding UTF8

    Assert-File -Path $Path -Label 'Projet temporaire de packaging'
}

# ============================================================
# Exécution
# ============================================================

try {
    Write-Host
    Write-Host '============================================================'
    Write-Host 'Build et génération du package NuGet STYX'
    Write-Host '============================================================'

    # --------------------------------------------------------
    # Validation des outils
    # --------------------------------------------------------

    Assert-Command -Name 'dotnet'

    # --------------------------------------------------------
    # Configuration STYX (modules\StyxBuild.psm1) : racine du dépôt,
    # solution et projets publiés, avec leur sous-dossier dans le package.
    # --------------------------------------------------------

    $config = Get-StyxConfiguration -ScriptDirectory $PSScriptRoot

    $RepositoryRoot   = $config.RepositoryRoot
    $BackendDirectory = $config.BackendRoot
    $SolutionFile     = $config.SolutionPath
    $PackageId        = $config.DefaultPackageId

    # Archive applicative attendue par download_deploy.ps1 et deploy.ps1 :
    # content\styx_publish.zip dans le package, avec à sa racine
    # api\, hpclite\{scheduler, agent, runner}\ et taskflow\.
    $ApplicationArchiveName = $config.PackageArchiveName
    $ApplicationArchive     = Join-Path $WorkDirectory $ApplicationArchiveName

    # --------------------------------------------------------
    # Génération de la version
    # --------------------------------------------------------

    if ([string]::IsNullOrWhiteSpace($PackageVersion)) {
        $now = Get-Date

        $PackageVersion = '{0}.{1}.{2}' -f `
            $now.Year,
            $now.ToString('MMdd'),
            $now.ToString('HHmmss')
    }

    if ($PackageVersion -notmatch '^\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?$') {
        throw "La version NuGet '$PackageVersion' n'est pas valide."
    }

    # --------------------------------------------------------
    # Affichage de la configuration
    # --------------------------------------------------------

    Write-Host
    Write-Host "Repository           : $RepositoryRoot"
    Write-Host "Backend              : $BackendDirectory"
    Write-Host "Solution             : $SolutionFile"
    Write-Host "Configuration        : $Configuration"
    Write-Host "Package ID           : $PackageId"
    Write-Host "Package version      : $PackageVersion"
    Write-Host "Package destination  : $PackageOutputDirectory"
    Write-Host

    foreach ($project in $config.Projects) {
        Write-Host ('{0,-21}: {1}' -f $project.Name, $project.Project)
    }

    # Solution et projets : leur existence est contrôlée par
    # Get-StyxConfiguration.

    # --------------------------------------------------------
    # Initialisation des répertoires
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Initialisation des répertoires'
    Write-Host '============================================================'

    Initialize-Directory -Path $WorkDirectory

    New-Item `
        -ItemType Directory `
        -Path $PackageOutputDirectory `
        -Force | Out-Null

    # --------------------------------------------------------
    # Restore de la solution
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Restore de la solution'
    Write-Host '============================================================'

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'restore'
            $SolutionFile
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage 'Échec du restore de la solution.'

    # --------------------------------------------------------
    # Build des applications
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Build des applications'
    Write-Host '============================================================'

    foreach ($project in $config.Projects) {
        Build-Project `
            -Name $project.Name `
            -Project $project.Project `
            -OutputDirectory (Join-Path $PayloadDirectory $project.Folder)
    }

    # --------------------------------------------------------
    # Création de l'archive applicative
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host "Création de l'archive applicative"
    Write-Host '============================================================'

    New-StyxZip `
        -SourceDirectory $PayloadDirectory `
        -ZipFile $ApplicationArchive

    Assert-File -Path $ApplicationArchive -Label 'Archive applicative'

    Write-Host "Archive : $ApplicationArchive"

    # --------------------------------------------------------
    # Création du projet de packaging
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Création du projet NuGet temporaire'
    Write-Host '============================================================'

    New-PackProject -Path $PackProject

    # Supprime uniquement un package existant ayant la même version.
    $ExpectedPackageFile = Join-Path `
        $PackageOutputDirectory `
        "$PackageId.$PackageVersion.nupkg"

    if (Test-Path -LiteralPath $ExpectedPackageFile) {
        Remove-Item -LiteralPath $ExpectedPackageFile -Force
    }

    # --------------------------------------------------------
    # Restore du projet de packaging
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Restore du projet de packaging'
    Write-Host '============================================================'

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'restore'
            $PackProject
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage 'Échec du restore du projet de packaging.'

    # --------------------------------------------------------
    # Génération du package NuGet
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Génération du package NuGet'
    Write-Host '============================================================'

    $packStartTime = Get-Date

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'pack'
            $PackProject
            '--no-build'
            '--no-restore'
            '--configuration', 'Release'
            '--output', $PackageOutputDirectory
        ) `
        -ErrorMessage 'Échec de génération du package NuGet.'

    # NuGet peut normaliser la représentation de la version dans
    # le nom du fichier. On recherche donc le package effectivement
    # créé plutôt que de dépendre uniquement du nom attendu.
    $GeneratedPackage = Get-ChildItem `
        -LiteralPath $PackageOutputDirectory `
        -Filter "$PackageId.*.nupkg" `
        -File |
        Where-Object {
            $_.LastWriteTime -ge $packStartTime.AddSeconds(-2)
        } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1

    if ($null -eq $GeneratedPackage) {
        throw "Le package NuGet n'a pas été trouvé dans '$PackageOutputDirectory'."
    }

    # --------------------------------------------------------
    # Nettoyage
    # --------------------------------------------------------

    if (Test-Path -LiteralPath $WorkDirectory) {
        Remove-Item `
            -LiteralPath $WorkDirectory `
            -Recurse `
            -Force
    }

    # --------------------------------------------------------
    # Résultat
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================' -ForegroundColor Green
    Write-Host 'Package NuGet généré avec succès' -ForegroundColor Green
    Write-Host '============================================================' -ForegroundColor Green
    Write-Host
    Write-Host 'Package :'
    Write-Host "  $($GeneratedPackage.FullName)" -ForegroundColor Cyan
    Write-Host
    Write-Host "Contenu : content\$ApplicationArchiveName, avec :"
    foreach ($project in $config.Projects) {
        Write-Host "  $($project.Folder)"
    }
    Write-Host

    exit 0
}
catch {
    Write-Host
    Write-Host '============================================================' -ForegroundColor Red
    Write-Host 'ERREUR pendant le build ou la génération du package' -ForegroundColor Red
    Write-Host '============================================================' -ForegroundColor Red
    Write-Host
    Write-Host $_.Exception.Message -ForegroundColor Red
    Write-Host
    Write-Host 'Répertoire de diagnostic conservé :'
    Write-Host "  $WorkDirectory"
    Write-Host

    exit 1
}
````

## int/package.ps1

````powershell
#requires -Version 5.1

<#
.SYNOPSIS
    Compile les applications STYX et génère le package NuGet Styx.Publish en
    intégration (machine du runner), sans git.

.DESCRIPTION
    Version d'intégration de dev\generate_package.ps1, lancée par le runner
    après un merge dans main :
    1. restaure la solution avec les sources NuGet du dépôt ;
    2. compile chaque application en Release dans un dossier de travail ;
    3. génère Styx.Publish.<PackageVersion>.nupkg dans OutputDirectory.

    La version est fournie par le runner (numéro du pipeline externe GitLab).
    Le script ne pousse rien : la publication se fait avec
    push-artifactory.ps1.

.PARAMETER RepositoryRoot
    Racine des sources, obligatoire : git n'est pas disponible en intégration.

.PARAMETER PackageVersion
    Version NuGet du package (1.2.3, 1.2.3.4, suffixe -xxx accepté).

.PARAMETER OutputDirectory
    Dossier où le package est écrit. Le dossier de travail y est créé
    (_work) et supprimé en cas de succès.

.EXAMPLE
    .\package.ps1 -RepositoryRoot D:\ci\build -PackageVersion 1.0.913231 -OutputDirectory D:\ci\packages\1.0.913231

.NOTES
    Code de sortie : 0 succès, 1 erreur.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $RepositoryRoot,

    [Parameter(Mandatory)]
    [string] $PackageVersion,

    [Parameter(Mandatory)]
    [string] $OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Solution et projets publiés : modules\StyxBuild.psm1.
Import-Module (Join-Path $PSScriptRoot '..\modules\StyxBuild.psm1') -Force

# ============================================================
# Configuration
# ============================================================

# En intégration, les applications sont toujours compilées en Release.
$Configuration = 'Release'

$PackageOutputDirectory = $OutputDirectory
$WorkDirectory          = Join-Path $OutputDirectory '_work'
$PayloadDirectory       = Join-Path $WorkDirectory 'payload'
$PackProject            = Join-Path $WorkDirectory 'Styx.Publish.Pack.csproj'


# ============================================================
# Fonctions
# ============================================================

function Assert-Command {
    param(
        [Parameter(Mandatory)]
        [string] $Name
    )

    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "La commande '$Name' est introuvable dans le PATH."
    }
}

function Assert-File {
    param(
        [Parameter(Mandatory)]
        [string] $Path,

        [Parameter(Mandatory)]
        [string] $Label
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Label introuvable : $Path"
    }
}

function Invoke-NativeCommand {
    param(
        [Parameter(Mandatory)]
        [string] $Command,

        [Parameter()]
        [string[]] $Arguments = @(),

        [Parameter()]
        [string] $ErrorMessage = "La commande '$Command' a échoué."
    )

    Write-Host
    Write-Host "> $Command $($Arguments -join ' ')" -ForegroundColor DarkGray

    & $Command @Arguments

    if ($LASTEXITCODE -ne 0) {
        throw "$ErrorMessage Code de sortie : $LASTEXITCODE"
    }
}

function Initialize-Directory {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Recurse -Force
    }

    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

function Build-Project {
    param(
        [Parameter(Mandatory)]
        [string] $Name,

        [Parameter(Mandatory)]
        [string] $Project,

        [Parameter(Mandatory)]
        [string] $OutputDirectory
    )

    Assert-File -Path $Project -Label "Projet $Name"

    New-Item `
        -ItemType Directory `
        -Path $OutputDirectory `
        -Force | Out-Null

    Write-Host
    Write-Host '------------------------------------------------------------'
    Write-Host "Publication : $Name"
    Write-Host "Projet      : $Project"
    Write-Host "Sortie      : $OutputDirectory"
    Write-Host '------------------------------------------------------------'

    # publish, et non build : publish produit ce qu'il faut pour le
    # déploiement, dont le web.config de l'API, sans lequel IIS ne lance
    # pas l'application.
    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'publish'
            $Project
            '--configuration', $Configuration
            '--no-restore'
            '--output', $OutputDirectory
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage "Échec de la publication de $Name."
}

function New-PackProject {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    # PackageVersion est volontairement distinct de Version.
    # La génération des informations d'assembly est désactivée afin
    # qu'une version NuGet telle que 2026.1117.170057 ne soit pas
    # utilisée comme version d'assembly .NET.
    $projectContent = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>

    <PackageId>$PackageId</PackageId>
    <PackageVersion>$PackageVersion</PackageVersion>

    <Authors>STYX</Authors>
    <Company>STYX</Company>
    <Description>Binaires issus du build des applications backend STYX.</Description>

    <PackageRequireLicenseAcceptance>false</PackageRequireLicenseAcceptance>
    <IsPackable>true</IsPackable>

    <IncludeBuildOutput>false</IncludeBuildOutput>
    <SuppressDependenciesWhenPacking>true</SuppressDependenciesWhenPacking>
    <EnableDefaultItems>false</EnableDefaultItems>

    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>

    <NoWarn>NU5100</NoWarn>
  </PropertyGroup>

  <ItemGroup>
    <None
      Include="$ApplicationArchiveName"
      Pack="true"
      PackagePath="content\" />
  </ItemGroup>
</Project>
"@

    Set-Content `
        -LiteralPath $Path `
        -Value $projectContent `
        -Encoding UTF8

    Assert-File -Path $Path -Label 'Projet temporaire de packaging'
}

# ============================================================
# Exécution
# ============================================================

try {
    Write-Host
    Write-Host '============================================================'
    Write-Host 'Build et génération du package NuGet STYX'
    Write-Host '============================================================'

    # --------------------------------------------------------
    # Validation des outils
    # --------------------------------------------------------

    Assert-Command -Name 'dotnet'

    # --------------------------------------------------------
    # Racine des sources (fournie par le runner, sans git)
    # --------------------------------------------------------

    # Configuration STYX (modules\StyxBuild.psm1), environnement int :
    # solution et projets publiés, avec leur sous-dossier dans le package.
    $config = Get-StyxConfiguration -RepositoryRoot $RepositoryRoot -Environment 'int'

    $RepositoryRoot   = $config.RepositoryRoot
    $BackendDirectory = $config.BackendRoot
    $SolutionFile     = $config.SolutionPath
    $PackageId        = $config.DefaultPackageId

    # Archive applicative attendue par download_deploy.ps1 et deploy.ps1 :
    # content\styx_publish.zip dans le package, avec à sa racine
    # api\, hpclite\{scheduler, agent, runner}\ et taskflow\.
    $ApplicationArchiveName = $config.PackageArchiveName
    $ApplicationArchive     = Join-Path $WorkDirectory $ApplicationArchiveName

    # Paquets NuGet restaurés dans un dossier propre au build (vidé avec les
    # sources à chaque commit), et non dans le cache de la machine : chaque
    # build vérifie que les sources de nuget.config suffisent.
    $env:NUGET_PACKAGES       = Join-Path $RepositoryRoot '.nuget\packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $RepositoryRoot '.nuget\http-cache'

    Write-Host "Paquets NuGet : $env:NUGET_PACKAGES"

    # --------------------------------------------------------
    # Sources NuGet
    # --------------------------------------------------------

    # Le projet de packaging est créé hors du dépôt : on lui donne
    # explicitement les sources NuGet du dépôt.
    $NuGetConfig      = Join-Path $BackendDirectory 'nuget.config'

    # --------------------------------------------------------
    # Génération de la version
    # --------------------------------------------------------

    if ($PackageVersion -notmatch '^\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?$') {
        throw "La version NuGet '$PackageVersion' n'est pas valide."
    }

    # --------------------------------------------------------
    # Affichage de la configuration
    # --------------------------------------------------------

    Write-Host
    Write-Host "Repository           : $RepositoryRoot"
    Write-Host "Backend              : $BackendDirectory"
    Write-Host "Solution             : $SolutionFile"
    Write-Host "Configuration        : $Configuration"
    Write-Host "Package ID           : $PackageId"
    Write-Host "Package version      : $PackageVersion"
    Write-Host "Package destination  : $PackageOutputDirectory"
    Write-Host

    foreach ($project in $config.Projects) {
        Write-Host ('{0,-21}: {1}' -f $project.Name, $project.Project)
    }

    # --------------------------------------------------------
    # Validation des fichiers
    # --------------------------------------------------------

    # Solution et projets : leur existence est contrôlée par
    # Get-StyxConfiguration.
    Assert-File -Path $NuGetConfig -Label 'Configuration NuGet'

    # --------------------------------------------------------
    # Initialisation des répertoires
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Initialisation des répertoires'
    Write-Host '============================================================'

    Initialize-Directory -Path $WorkDirectory

    New-Item `
        -ItemType Directory `
        -Path $PackageOutputDirectory `
        -Force | Out-Null

    # --------------------------------------------------------
    # Restore de la solution
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Restore de la solution'
    Write-Host '============================================================'

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'restore'
            $SolutionFile
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage 'Échec du restore de la solution.'

    # --------------------------------------------------------
    # Build des applications
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Build des applications'
    Write-Host '============================================================'

    foreach ($project in $config.Projects) {
        Build-Project `
            -Name $project.Name `
            -Project $project.Project `
            -OutputDirectory (Join-Path $PayloadDirectory $project.Folder)
    }

    # --------------------------------------------------------
    # Création de l'archive applicative
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host "Création de l'archive applicative"
    Write-Host '============================================================'

    New-StyxZip `
        -SourceDirectory $PayloadDirectory `
        -ZipFile $ApplicationArchive

    Assert-File -Path $ApplicationArchive -Label 'Archive applicative'

    Write-Host "Archive : $ApplicationArchive"

    # --------------------------------------------------------
    # Création du projet de packaging
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Création du projet NuGet temporaire'
    Write-Host '============================================================'

    New-PackProject -Path $PackProject

    # Supprime uniquement un package existant ayant la même version.
    $ExpectedPackageFile = Join-Path `
        $PackageOutputDirectory `
        "$PackageId.$PackageVersion.nupkg"

    if (Test-Path -LiteralPath $ExpectedPackageFile) {
        Remove-Item -LiteralPath $ExpectedPackageFile -Force
    }

    # --------------------------------------------------------
    # Restore du projet de packaging
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Restore du projet de packaging'
    Write-Host '============================================================'

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'restore'
            $PackProject
            '--configfile', $NuGetConfig
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage 'Échec du restore du projet de packaging.'

    # --------------------------------------------------------
    # Génération du package NuGet
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host 'Génération du package NuGet'
    Write-Host '============================================================'

    $packStartTime = Get-Date

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'pack'
            $PackProject
            '--no-build'
            '--no-restore'
            '--configuration', 'Release'
            '--output', $PackageOutputDirectory
        ) `
        -ErrorMessage 'Échec de génération du package NuGet.'

    # NuGet peut normaliser la représentation de la version dans
    # le nom du fichier. On recherche donc le package effectivement
    # créé plutôt que de dépendre uniquement du nom attendu.
    $GeneratedPackage = Get-ChildItem `
        -LiteralPath $PackageOutputDirectory `
        -Filter "$PackageId.*.nupkg" `
        -File |
        Where-Object {
            $_.LastWriteTime -ge $packStartTime.AddSeconds(-2)
        } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1

    if ($null -eq $GeneratedPackage) {
        throw "Le package NuGet n'a pas été trouvé dans '$PackageOutputDirectory'."
    }

    # --------------------------------------------------------
    # Nettoyage
    # --------------------------------------------------------

    if (Test-Path -LiteralPath $WorkDirectory) {
        Remove-Item `
            -LiteralPath $WorkDirectory `
            -Recurse `
            -Force
    }

    # --------------------------------------------------------
    # Résultat
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================' -ForegroundColor Green
    Write-Host 'Package NuGet généré avec succès' -ForegroundColor Green
    Write-Host '============================================================' -ForegroundColor Green
    Write-Host
    Write-Host 'Package :'
    Write-Host "  $($GeneratedPackage.FullName)" -ForegroundColor Cyan
    Write-Host
    Write-Host "Contenu : content\$ApplicationArchiveName, avec :"
    foreach ($project in $config.Projects) {
        Write-Host "  $($project.Folder)"
    }
    Write-Host

    exit 0
}
catch {
    Write-Host
    Write-Host '============================================================' -ForegroundColor Red
    Write-Host 'ERREUR pendant le build ou la génération du package' -ForegroundColor Red
    Write-Host '============================================================' -ForegroundColor Red
    Write-Host
    Write-Host $_.Exception.Message -ForegroundColor Red
    Write-Host
    Write-Host 'Répertoire de diagnostic conservé :'
    Write-Host "  $WorkDirectory"
    Write-Host

    exit 1
}
````
