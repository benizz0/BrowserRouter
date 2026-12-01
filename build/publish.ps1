<#
.SYNOPSIS
  Publie browserrouter.exe (win-x64) dans publish\<variante>\.
.DESCRIPTION
  Variantes :
    single           self-contained single-file, JIT
    single-r2r       idem + ReadyToRun (code précompilé, JIT seulement en complément)
    single-r2r-trim  idem + trimming (exe plus petit)
    aot              Native AOT : exe natif, sans JIT. Variante par défaut (démarrage ~2,5x plus rapide, 3 Mo).
                     Nécessite les outils C++ de Visual Studio (charge de travail "Desktop C++").
  Mesures de démarrage : build\benchmark.ps1, résultats dans docs\benchmark.md.
.EXAMPLE
  build\publish.ps1                         # aot dans publish\aot
.EXAMPLE
  build\publish.ps1 -Variant single,single-r2r,single-r2r-trim,aot
.EXAMPLE
  build\publish.ps1 -Variant aot -Output C:\Tools\BrowserRouter
#>
[CmdletBinding()]
param(
    [ValidateSet('single', 'single-r2r', 'single-r2r-trim', 'aot')]
    [string[]]$Variant = @('aot'),
    [string]$Output,
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\BrowserRouter\BrowserRouter.csproj'

if ($Output -and $Variant.Count -gt 1) { throw '-Output ne peut être utilisé qu''avec une seule variante.' }

$flags = @{
    'single'          = @('--self-contained', 'true', '-p:PublishSingleFile=true')
    'single-r2r'      = @('--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishReadyToRun=true')
    'single-r2r-trim' = @('--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishReadyToRun=true', '-p:PublishTrimmed=true')
    'aot'             = @('-p:PublishAot=true')
}

if ($Variant -contains 'aot') {
    # L'ILCompiler .NET 8 appelle vswhere.exe sans chemin : il doit être dans le PATH.
    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    $vswhere = Join-Path $installer 'vswhere.exe'
    $vcTools = if (Test-Path $vswhere) {
        & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    }
    if (-not $vcTools) {
        throw ("Native AOT nécessite les outils C++ de Visual Studio (Build Tools, charge de travail 'Développement Desktop en C++'). " +
            "Sans eux : build\publish.ps1 -Variant single-r2r-trim")
    }
    if ($env:PATH -notlike "*$installer*") { $env:PATH = "$installer;$env:PATH" }
}

foreach ($name in $Variant) {
    $destination = if ($Output) { $Output } else { Join-Path $root "publish\$name" }
    if (Test-Path $destination) { Remove-Item $destination -Recurse -Force }

    Write-Host "== $name -> $destination"
    dotnet publish $project -c $Configuration -r $Runtime -o $destination @($flags[$name])
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish a échoué pour la variante $name" }

    $exe = Get-Item (Join-Path $destination 'browserrouter.exe')
    '{0,-16} {1,8:N1} Mo  {2}' -f $name, ($exe.Length / 1MB), $exe.FullName
}
