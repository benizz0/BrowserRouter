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

  -ModernContextMenu : ajoute à côté de l'exe le menu contextuel moderne de Windows 11 :
    BrowserRouter.Shell.dll    DLL COM (Native AOT, outils C++ de Visual Studio requis)
    BrowserRouter.Shell.msix   package d'identité non signé (MakeAppx.exe du SDK Windows requis)
    browserrouter.png          logo du package (image 256 px de app.ico)
  Installation : build\install.ps1 -AllUsers -ModernContextMenu.
.EXAMPLE
  build\publish.ps1                         # aot dans publish\aot
.EXAMPLE
  build\publish.ps1 -Variant single,single-r2r,single-r2r-trim,aot
.EXAMPLE
  build\publish.ps1 -Variant aot -Output C:\Tools\BrowserRouter
.EXAMPLE
  build\publish.ps1 -ModernContextMenu      # aot + menu moderne dans publish\aot
#>
[CmdletBinding()]
param(
    [ValidateSet('single', 'single-r2r', 'single-r2r-trim', 'aot')]
    [string[]]$Variant = @('aot'),
    [string]$Output,
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$ModernContextMenu
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\BrowserRouter\BrowserRouter.csproj'
$shellProject = Join-Path $root 'src\BrowserRouter.Shell\BrowserRouter.Shell.csproj'
$shellManifest = Join-Path $root 'src\BrowserRouter.Shell\AppxManifest.xml'
$icon = Join-Path $root 'src\BrowserRouter\app.ico'

if ($Output -and $Variant.Count -gt 1) { throw '-Output ne peut être utilisé qu''avec une seule variante.' }

# MakeAppx.exe le plus récent du SDK Windows (x64).
function Find-MakeAppx {
    $bin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $found = Get-ChildItem $bin -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64\makeappx.exe' } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $found) { throw 'MakeAppx.exe introuvable : installer le SDK Windows 10/11 (composant des Build Tools Visual Studio).' }
    return $found
}

# Plus grande image PNG de app.ico (make-icon.ps1 stocke chaque taille en PNG) : logo du package.
function Export-IconPng([string]$IcoPath, [string]$PngPath) {
    $bytes = [IO.File]::ReadAllBytes($IcoPath)
    $count = [BitConverter]::ToUInt16($bytes, 4)
    $best = $null
    for ($i = 0; $i -lt $count; $i++) {
        $entry = 6 + 16 * $i
        $width = if ($bytes[$entry] -eq 0) { 256 } else { $bytes[$entry] }
        $size = [BitConverter]::ToInt32($bytes, $entry + 8)
        $offset = [BitConverter]::ToInt32($bytes, $entry + 12)
        $isPng = $bytes[$offset] -eq 0x89 -and $bytes[$offset + 1] -eq 0x50
        if ($isPng -and (-not $best -or $width -gt $best.Width)) { $best = @{ Width = $width; Size = $size; Offset = $offset } }
    }
    if (-not $best) { throw "Aucune image PNG dans $IcoPath (relancer build\make-icon.ps1)." }
    [IO.File]::WriteAllBytes($PngPath, $bytes[$best.Offset..($best.Offset + $best.Size - 1)])
}

# DLL COM (Native AOT), package d'identité et logo, à côté de browserrouter.exe.
function Publish-ModernContextMenu([string]$Destination) {
    $staging = Join-Path $root 'publish\obj\shell'
    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
    dotnet publish $shellProject -c $Configuration -r $Runtime -o $staging -p:PublishAot=true
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish a échoué pour BrowserRouter.Shell' }
    Copy-Item (Join-Path $staging 'BrowserRouter.Shell.dll') $Destination -Force
    Export-IconPng $icon (Join-Path $Destination 'browserrouter.png')

    # Le package ne contient que le manifeste (/nv : les fichiers référencés sont dans le dossier externe).
    $layout = Join-Path $root 'publish\obj\msix'
    if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $layout | Out-Null
    Copy-Item $shellManifest (Join-Path $layout 'AppxManifest.xml')
    $msix = Join-Path $Destination 'BrowserRouter.Shell.msix'
    & (Find-MakeAppx) pack /o /nv /d $layout /p $msix | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx a échoué (code $LASTEXITCODE)" }
    foreach ($name in 'BrowserRouter.Shell.dll', 'BrowserRouter.Shell.msix', 'browserrouter.png') {
        $file = Get-Item (Join-Path $Destination $name)
        '{0,-24} {1,8:N1} Ko  {2}' -f $name, ($file.Length / 1KB), $file.FullName
    }
}

$flags = @{
    'single'          = @('--self-contained', 'true', '-p:PublishSingleFile=true')
    'single-r2r'      = @('--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishReadyToRun=true')
    'single-r2r-trim' = @('--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishReadyToRun=true', '-p:PublishTrimmed=true')
    'aot'             = @('-p:PublishAot=true')
}

if ($Variant -contains 'aot' -or $ModernContextMenu) {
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
    if ($ModernContextMenu) { Publish-ModernContextMenu $destination }
}
