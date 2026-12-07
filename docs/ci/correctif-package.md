# Correctif : structure du package Styx.Publish

## Le problème

`download_deploy.ps1` et `deploy.ps1` attendent dans le package un fichier `content\styx_publish.zip`, qui contient à sa racine `api\`, `hpclite\{scheduler, agent, runner}\` et `taskflow\`.

Les scripts de fabrication (`dev/generate_package.ps1` et `int/package.ps1`) plaçaient les dossiers directement dans `tools\` : aucun package produit ainsi n'est déployable.

## La correction

Seule la fabrication change ; `download_deploy.ps1` et `deploy.ps1` ne bougent pas. Dans les deux scripts :

1. nouvelle fonction `New-ApplicationArchive`, qui zippe le dossier `payload` en `styx_publish.zip` (séparateurs « / ») ;
2. le projet de packaging embarque ce zip dans `content\` au lieu des dossiers dans `tools\` ;
3. nouvelle étape « Création de l'archive applicative » entre la compilation et le packaging, et message final mis à jour.

`generate_package.ps1` ci-dessous part de la version transcrite le 20/11. Si le fichier a changé depuis, n'appliquer que ces trois changements.

Les deux scripts sont à enregistrer en **UTF-8 avec BOM**.

## Tester sur un poste de développeur

1. Remplacer `src/scripts/devops/dev/generate_package.ps1` par la version ci-dessous.
2. Depuis `src/scripts/devops/dev`, dans une fenêtre PowerShell :
   ```powershell
   .\generate_package.ps1 -PackageVersion 1.0.0-test
   ```
   Vous devez voir, à la fin : `Contenu : content\styx_publish.zip, avec :` puis les cinq dossiers.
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

# ============================================================
# Configuration
# ============================================================

$PackageId = 'Styx.Publish'

$PackageOutputDirectory = Join-Path $env:TEMP 'styx_packages'
$WorkDirectory          = Join-Path $env:TEMP 'styx_package_work'
$PayloadDirectory       = Join-Path $WorkDirectory 'payload'
$PackProject            = Join-Path $WorkDirectory 'Styx.Publish.Pack.csproj'

# Archive applicative attendue par download_deploy.ps1 et deploy.ps1 :
# content\styx_publish.zip dans le package, avec à sa racine
# api\, hpclite\{scheduler, agent, runner}\ et taskflow\.
$ApplicationArchiveName = 'styx_publish.zip'
$ApplicationArchive     = Join-Path $WorkDirectory $ApplicationArchiveName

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
    Write-Host "Build  : $Name"
    Write-Host "Projet : $Project"
    Write-Host "Sortie : $OutputDirectory"
    Write-Host '------------------------------------------------------------'

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'build'
            $Project
            '--configuration', $Configuration
            '--no-restore'
            '--output', $OutputDirectory
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage "Échec du build de $Name."
}

function New-ApplicationArchive {
    param(
        [Parameter(Mandatory)]
        [string] $SourceDirectory,

        [Parameter(Mandatory)]
        [string] $ArchiveFile
    )

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $source = [IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\', '/')

    if (Test-Path -LiteralPath $ArchiveFile) {
        Remove-Item -LiteralPath $ArchiveFile -Force
    }

    $archive = [IO.Compression.ZipFile]::Open(
        $ArchiveFile,
        [IO.Compression.ZipArchiveMode]::Create
    )

    try {
        foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File -Force) {
            # Séparateurs « / » : format standard des archives zip.
            $entryName = $file.FullName.Substring($source.Length + 1).Replace('\', '/')

            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,
                $file.FullName,
                $entryName,
                [IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
    finally {
        $archive.Dispose()
    }

    Assert-File -Path $ArchiveFile -Label 'Archive applicative'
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

    Assert-Command -Name 'git'
    Assert-Command -Name 'dotnet'

    # --------------------------------------------------------
    # Détection du repository Git
    # --------------------------------------------------------

    $ScriptDirectory = $PSScriptRoot

    if ([string]::IsNullOrWhiteSpace($ScriptDirectory)) {
        $ScriptDirectory = (Get-Location).Path
    }

    $RepositoryRoot = & git -C $ScriptDirectory rev-parse --show-toplevel

    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($RepositoryRoot)) {
        throw "Impossible de détecter la racine du repository Git depuis '$ScriptDirectory'."
    }

    $RepositoryRoot = $RepositoryRoot.Trim()

    # --------------------------------------------------------
    # Chemins des projets
    # --------------------------------------------------------

    $BackendDirectory = Join-Path $RepositoryRoot 'src\backend'
    $SolutionFile     = Join-Path $BackendDirectory 'styxapipoc.sln'

    $ApiProject = Join-Path `
        $BackendDirectory `
        'Styx.WebApi\Styx.Front.WebApi.csproj'

    $HpcLiteSchedulerProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.HpcLite\scheduler\Styx.Application.HpcLite.Scheduler.csproj'

    $HpcLiteAgentProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.HpcLite\agent\Styx.Application.HpcLite.Agent.csproj'

    $HpcLiteRunnerProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.HpcLite\runner\Styx.Application.HpcLite.Runner.csproj'

    $TaskflowProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.TaskFlow\runner\Styx.Application.TaskFlow.Runner.csproj'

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
    Write-Host "API                  : $ApiProject"
    Write-Host "HPC Lite Scheduler   : $HpcLiteSchedulerProject"
    Write-Host "HPC Lite Agent       : $HpcLiteAgentProject"
    Write-Host "HPC Lite Runner      : $HpcLiteRunnerProject"
    Write-Host "Taskflow             : $TaskflowProject"

    # --------------------------------------------------------
    # Validation des fichiers
    # --------------------------------------------------------

    Assert-File -Path $SolutionFile -Label 'Solution'
    Assert-File -Path $ApiProject -Label 'Projet API'

    Assert-File `
        -Path $HpcLiteSchedulerProject `
        -Label 'Projet HPC Lite Scheduler'

    Assert-File `
        -Path $HpcLiteAgentProject `
        -Label 'Projet HPC Lite Agent'

    Assert-File `
        -Path $HpcLiteRunnerProject `
        -Label 'Projet HPC Lite Runner'

    Assert-File `
        -Path $TaskflowProject `
        -Label 'Projet Taskflow'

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

    $ApiOutput = Join-Path $PayloadDirectory 'api'

    $HpcLiteSchedulerOutput = Join-Path `
        $PayloadDirectory `
        'hpclite\scheduler'

    $HpcLiteAgentOutput = Join-Path `
        $PayloadDirectory `
        'hpclite\agent'

    $HpcLiteRunnerOutput = Join-Path `
        $PayloadDirectory `
        'hpclite\runner'

    $TaskflowOutput = Join-Path `
        $PayloadDirectory `
        'taskflow'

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

    Build-Project `
        -Name 'API' `
        -Project $ApiProject `
        -OutputDirectory $ApiOutput

    Build-Project `
        -Name 'HPC Lite Scheduler' `
        -Project $HpcLiteSchedulerProject `
        -OutputDirectory $HpcLiteSchedulerOutput

    Build-Project `
        -Name 'HPC Lite Agent' `
        -Project $HpcLiteAgentProject `
        -OutputDirectory $HpcLiteAgentOutput

    Build-Project `
        -Name 'HPC Lite Runner' `
        -Project $HpcLiteRunnerProject `
        -OutputDirectory $HpcLiteRunnerOutput

    Build-Project `
        -Name 'Taskflow' `
        -Project $TaskflowProject `
        -OutputDirectory $TaskflowOutput

    # --------------------------------------------------------
    # Création de l'archive applicative
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host "Création de l'archive applicative"
    Write-Host '============================================================'

    New-ApplicationArchive `
        -SourceDirectory $PayloadDirectory `
        -ArchiveFile $ApplicationArchive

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
    Write-Host '  api'
    Write-Host '  hpclite\scheduler'
    Write-Host '  hpclite\agent'
    Write-Host '  hpclite\runner'
    Write-Host '  taskflow'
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

# ============================================================
# Configuration
# ============================================================

# En intégration, les applications sont toujours compilées en Release.
$Configuration = 'Release'

$PackageId = 'Styx.Publish'

$PackageOutputDirectory = $OutputDirectory
$WorkDirectory          = Join-Path $OutputDirectory '_work'
$PayloadDirectory       = Join-Path $WorkDirectory 'payload'
$PackProject            = Join-Path $WorkDirectory 'Styx.Publish.Pack.csproj'

# Archive applicative attendue par download_deploy.ps1 et deploy.ps1 :
# content\styx_publish.zip dans le package, avec à sa racine
# api\, hpclite\{scheduler, agent, runner}\ et taskflow\.
$ApplicationArchiveName = 'styx_publish.zip'
$ApplicationArchive     = Join-Path $WorkDirectory $ApplicationArchiveName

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
    Write-Host "Build  : $Name"
    Write-Host "Projet : $Project"
    Write-Host "Sortie : $OutputDirectory"
    Write-Host '------------------------------------------------------------'

    Invoke-NativeCommand `
        -Command 'dotnet' `
        -Arguments @(
            'build'
            $Project
            '--configuration', $Configuration
            '--no-restore'
            '--output', $OutputDirectory
            '-p:NuGetAudit=false'
        ) `
        -ErrorMessage "Échec du build de $Name."
}

function New-ApplicationArchive {
    param(
        [Parameter(Mandatory)]
        [string] $SourceDirectory,

        [Parameter(Mandatory)]
        [string] $ArchiveFile
    )

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $source = [IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\', '/')

    if (Test-Path -LiteralPath $ArchiveFile) {
        Remove-Item -LiteralPath $ArchiveFile -Force
    }

    $archive = [IO.Compression.ZipFile]::Open(
        $ArchiveFile,
        [IO.Compression.ZipArchiveMode]::Create
    )

    try {
        foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File -Force) {
            # Séparateurs « / » : format standard des archives zip.
            $entryName = $file.FullName.Substring($source.Length + 1).Replace('\', '/')

            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,
                $file.FullName,
                $entryName,
                [IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
    finally {
        $archive.Dispose()
    }

    Assert-File -Path $ArchiveFile -Label 'Archive applicative'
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

    if (-not (Test-Path -LiteralPath $RepositoryRoot -PathType Container)) {
        throw "Racine des sources introuvable : $RepositoryRoot"
    }

    $RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot).TrimEnd('\')

    # Paquets NuGet restaurés dans un dossier propre au build (vidé avec les
    # sources à chaque commit), et non dans le cache de la machine : chaque
    # build vérifie que les sources de nuget.config suffisent.
    $env:NUGET_PACKAGES       = Join-Path $RepositoryRoot '.nuget\packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $RepositoryRoot '.nuget\http-cache'

    Write-Host "Paquets NuGet : $env:NUGET_PACKAGES"

    # --------------------------------------------------------
    # Chemins des projets
    # --------------------------------------------------------

    $BackendDirectory = Join-Path $RepositoryRoot 'src\backend'
    $SolutionFile     = Join-Path $BackendDirectory 'styxapipoc.sln'

    # Le projet de packaging est créé hors du dépôt : on lui donne
    # explicitement les sources NuGet du dépôt.
    $NuGetConfig      = Join-Path $BackendDirectory 'nuget.config'

    $ApiProject = Join-Path `
        $BackendDirectory `
        'Styx.WebApi\Styx.Front.WebApi.csproj'

    $HpcLiteSchedulerProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.HpcLite\scheduler\Styx.Application.HpcLite.Scheduler.csproj'

    $HpcLiteAgentProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.HpcLite\agent\Styx.Application.HpcLite.Agent.csproj'

    $HpcLiteRunnerProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.HpcLite\runner\Styx.Application.HpcLite.Runner.csproj'

    $TaskflowProject = Join-Path `
        $BackendDirectory `
        'Styx.Application.TaskFlow\runner\Styx.Application.TaskFlow.Runner.csproj'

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
    Write-Host "API                  : $ApiProject"
    Write-Host "HPC Lite Scheduler   : $HpcLiteSchedulerProject"
    Write-Host "HPC Lite Agent       : $HpcLiteAgentProject"
    Write-Host "HPC Lite Runner      : $HpcLiteRunnerProject"
    Write-Host "Taskflow             : $TaskflowProject"

    # --------------------------------------------------------
    # Validation des fichiers
    # --------------------------------------------------------

    Assert-File -Path $SolutionFile -Label 'Solution'
    Assert-File -Path $NuGetConfig -Label 'Configuration NuGet'
    Assert-File -Path $ApiProject -Label 'Projet API'

    Assert-File `
        -Path $HpcLiteSchedulerProject `
        -Label 'Projet HPC Lite Scheduler'

    Assert-File `
        -Path $HpcLiteAgentProject `
        -Label 'Projet HPC Lite Agent'

    Assert-File `
        -Path $HpcLiteRunnerProject `
        -Label 'Projet HPC Lite Runner'

    Assert-File `
        -Path $TaskflowProject `
        -Label 'Projet Taskflow'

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

    $ApiOutput = Join-Path $PayloadDirectory 'api'

    $HpcLiteSchedulerOutput = Join-Path `
        $PayloadDirectory `
        'hpclite\scheduler'

    $HpcLiteAgentOutput = Join-Path `
        $PayloadDirectory `
        'hpclite\agent'

    $HpcLiteRunnerOutput = Join-Path `
        $PayloadDirectory `
        'hpclite\runner'

    $TaskflowOutput = Join-Path `
        $PayloadDirectory `
        'taskflow'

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

    Build-Project `
        -Name 'API' `
        -Project $ApiProject `
        -OutputDirectory $ApiOutput

    Build-Project `
        -Name 'HPC Lite Scheduler' `
        -Project $HpcLiteSchedulerProject `
        -OutputDirectory $HpcLiteSchedulerOutput

    Build-Project `
        -Name 'HPC Lite Agent' `
        -Project $HpcLiteAgentProject `
        -OutputDirectory $HpcLiteAgentOutput

    Build-Project `
        -Name 'HPC Lite Runner' `
        -Project $HpcLiteRunnerProject `
        -OutputDirectory $HpcLiteRunnerOutput

    Build-Project `
        -Name 'Taskflow' `
        -Project $TaskflowProject `
        -OutputDirectory $TaskflowOutput

    # --------------------------------------------------------
    # Création de l'archive applicative
    # --------------------------------------------------------

    Write-Host
    Write-Host '============================================================'
    Write-Host "Création de l'archive applicative"
    Write-Host '============================================================'

    New-ApplicationArchive `
        -SourceDirectory $PayloadDirectory `
        -ArchiveFile $ApplicationArchive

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
    Write-Host '  api'
    Write-Host '  hpclite\scheduler'
    Write-Host '  hpclite\agent'
    Write-Host '  hpclite\runner'
    Write-Host '  taskflow'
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
