<#
.SYNOPSIS
  Génère un .wsb concret depuis templates\<Template>.wsb.template et lance éventuellement la sandbox.
.EXAMPLE
  .\New-Sandbox.ps1 -Template Basic -Build -Launch
.EXAMPLE
  .\New-Sandbox.ps1 -Template Chrome -Launch
.EXAMPLE
  .\New-Sandbox.ps1 -Template Modern -Build -Launch
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Basic', 'Chrome', 'Modern')]
    [string]$Template,
    [switch]$Build,
    [switch]$Launch
)

$ErrorActionPreference = 'Stop'
$simRoot = $PSScriptRoot

if ($Build) { & (Join-Path $simRoot 'build.ps1') -ModernContextMenu:($Template -eq 'Modern') }

$requiredFiles = @('out\router\browserrouter.exe', 'out\simhelper\SimHelper.exe')
if ($Template -eq 'Modern') { $requiredFiles += @('out\router\BrowserRouter.Shell.dll', 'out\router\BrowserRouter.Shell.msix') }
foreach ($required in $requiredFiles) {
    if (-not (Test-Path (Join-Path $simRoot $required))) {
        throw "$required manquant : lancer .\build.ps1 (-ModernContextMenu pour Modern), ou ajouter -Build."
    }
}

$resultsDir = Join-Path $simRoot 'results'
$generatedDir = Join-Path $simRoot 'generated'
# Tous les HostFolder doivent exister, sinon la sandbox refuse de démarrer.
New-Item -ItemType Directory -Force -Path $resultsDir, $generatedDir, (Join-Path $simRoot 'installers') | Out-Null

$xml = Get-Content (Join-Path $simRoot "templates\$Template.wsb.template") -Raw -Encoding UTF8
$xml = [regex]::Replace($xml, '(?s)<!--.*?-->\s*', '')
$xml = $xml.Replace('{{SIM_ROOT}}', [Security.SecurityElement]::Escape($simRoot))
$xml = $xml.Replace('{{RESULTS_DIR}}', [Security.SecurityElement]::Escape($resultsDir))
[xml]$xml | Out-Null   # validation XML

$wsb = Join-Path $generatedDir "$Template.wsb"
Set-Content -Path $wsb -Value $xml -Encoding UTF8
Write-Host "Généré : $wsb"
Write-Host "Résultats : $resultsDir"

if ($Launch) {
    $sandboxExe = Join-Path $env:windir 'System32\WindowsSandbox.exe'
    if (-not (Test-Path $sandboxExe)) {
        throw "Windows Sandbox absente. Activer (admin, puis redémarrer) : Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All"
    }
    Start-Process $sandboxExe -ArgumentList "`"$wsb`""
}
