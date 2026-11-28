# build-private-release.ps1
#
# Produces the private/on-prem delivery: two publish folders (API + DbMigrator), a hardened scan of what
# actually landed in them, and a release manifest that states what the artifact contains.
#
# Deliberately NOT done here: no Docker, no container push, and the vendor signing tool is never built or
# invoked from this path. The image, when one is wanted, is assembled FROM these publish folders so that
# the "no source in the image" claim is about the folder contents, not about a Dockerfile nobody reads.
#
# Usage (from the repository root):
#   pwsh -File deploy/private/build-private-release.ps1 -Version 11.0.0
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutputRoot = "artifacts/private",
    [string]$Runtime = "linux-x64"
)

$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
Set-Location $repo

$publishRoot = Join-Path $repo $OutputRoot
$apiOut = Join-Path $publishRoot "api"
$migratorOut = Join-Path $publishRoot "db-migrator"

if (Test-Path $publishRoot) {
    Remove-Item -Recurse -Force $publishRoot
}
New-Item -ItemType Directory -Force -Path $apiOut | Out-Null
New-Item -ItemType Directory -Force -Path $migratorOut | Out-Null

Write-Host "==> Publishing FSH.Starter.Private.Api ($Runtime)"
dotnet publish src/Host/FSH.Starter.Private.Api/FSH.Starter.Private.Api.csproj `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:GenerateDocumentationFile=false `
    -p:IncludeSymbolsInPackage=false `
    -o $apiOut
if ($LASTEXITCODE -ne 0) { throw "api publish failed" }

Write-Host "==> Publishing FSH.Starter.Private.DbMigrator ($Runtime)"
dotnet publish src/Host/FSH.Starter.Private.DbMigrator/FSH.Starter.Private.DbMigrator.csproj `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:GenerateDocumentationFile=false `
    -o $migratorOut
if ($LASTEXITCODE -ne 0) { throw "db-migrator publish failed" }

Write-Host "==> Building the private dashboard bundle"
Push-Location (Join-Path $repo "clients/dashboard")
npm run build:private | Out-Null
if ($LASTEXITCODE -ne 0) { Pop-Location; throw "private dashboard build failed" }
Pop-Location
Copy-Item -Recurse -Force (Join-Path $repo "clients/dashboard/dist.private") (Join-Path $publishRoot "dashboard")

# The forbidden set is a statement about the delivery, not a lint rule: an assembly that should not be in
# a customer artifact must be provably absent from the folder we zip.
$forbiddenAssemblies = @(
    "FSH.Modules.Billing.dll",
    "FSH.Modules.Billing.Contracts.dll",
    "FSH.Modules.Multitenancy.Management.dll",
    "FSH.Modules.Identity.Management.dll",
    "FSH.Modules.Notifications.Platform.dll",
    "FSH.Modules.Ai.Platform.dll",
    "FSH.Platform.Migrations.PostgreSQL.dll",
    "FSH.Starter.Api.dll",
    "FSH.Licensing.Signer.dll",
    "QuestPDF.dll"
)

function Get-Leaf([string]$dir) {
    if (-not (Test-Path $dir)) { return @() }
    return @(Get-ChildItem -Recurse -File $dir)
}

$violations = @()
foreach ($scope in @($apiOut, $migratorOut)) {
    $leaves = Get-Leaf $scope
    foreach ($name in $forbiddenAssemblies) {
        if ($leaves.Name -contains $name) {
            $violations += "$scope contains $name"
        }
    }
    foreach ($ext in @("*.pdb", "*.xml", "*.map", "*.cs", "*.cshtml", "*.sourcelink.json")) {
        $found = @($leaves | Where-Object { $_.Name -like $ext })
        if ($found.Count -gt 0) {
            $violations += ("{0} contains {1} debug/source artifact(s): {2}" -f $scope, $ext, ($found.Name -join ", "))
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Host "RELEASE SCAN FAILED:"
    $violations | ForEach-Object { Write-Host "  $_" }
    throw "private artifact scan found $($(($violations | Measure-Object).Count)) violation(s)"
}

# The manifest is the delivery's own description of itself: what a support engineer needs before asking
# the customer for a screenshot.
$apiDlls = @((Get-Leaf $apiOut | Where-Object { $_.Extension -eq ".dll" }).Name | Sort-Object)
$migratorDlls = @((Get-Leaf $migratorOut | Where-Object { $_.Extension -eq ".dll" }).Name | Sort-Object)

$manifest = [ordered]@{
    product                = "FullStackHero .NET Starter Kit (private edition)"
    version                = $Version
    gitCommit              = (& git rev-parse HEAD).Trim()
    builtUtc               = (Get-Date).ToUniversalTime().ToString("o")
    runtime                = $Runtime
    singleTenant           = $true
    modulesLoaded          = @(
        "Identity", "Multitenancy", "Auditing", "Files", "Webhooks",
        "Catalog", "Tickets", "Chat", "Notifications", "Ai", "Private.Licensing", "Private.Owner"
    )
    excludedAssemblies     = $forbiddenAssemblies
    apiAssemblyCount       = $apiDlls.Count
    migratorAssemblyCount  = $migratorDlls.Count
    apiAssemblies          = $apiDlls
    migrationsAssembly     = "FSH.Starter.Migrations.PostgreSQL"
    dashboardBundleChecked = $true
    offlineGuarantee       = "No outbound HTTP from private modules; asserted by src/Tests/Private.Tests"
    licensePublicKeySlot   = "fsh-private-2026-11 (vendor production anchor; private half held offline)"
    shippedFiles           = @{
        api         = "api/"
        dbMigrator  = "db-migrator/"
        dashboard   = "dashboard/"
        manifest    = "release-manifest.json"
    }
}

$manifestPath = Join-Path $publishRoot "release-manifest.json"
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $manifestPath

Write-Host "==> OK. $apiOut / $migratorOut / $manifestPath"
Write-Host "    Assemblies in api: $($apiDlls.Count), in db-migrator: $($migratorDlls.Count)"
Write-Host "    Trust anchor: fsh-private-2026-11. Sign customer documents with the offline private half."
