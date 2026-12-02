<#
  Publie browserrouter.exe et SimHelper.exe dans simulation\out\ (la Windows Sandbox n'a pas de runtime .NET 8).
  browserrouter.exe : même variante que la livraison (build\publish.ps1, aot par défaut).
  -ModernContextMenu : ajoute BrowserRouter.Shell.dll / .msix (scénario Modern).
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [ValidateSet('single', 'single-r2r', 'single-r2r-trim', 'aot')]
    [string]$RouterVariant = 'aot',
    [switch]$ModernContextMenu
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'

& (Join-Path $root 'build\publish.ps1') -Variant $RouterVariant -Output (Join-Path $out 'router') -Configuration $Configuration -ModernContextMenu:$ModernContextMenu

# SimHelper : self-contained single-file trimmed, copié plusieurs fois dans la sandbox (Postman.exe, code.exe, chrome.exe...).
$simHelperOut = Join-Path $out 'simhelper'
if (Test-Path $simHelperOut) { Remove-Item $simHelperOut -Recurse -Force }
dotnet publish (Join-Path $PSScriptRoot 'tools\SimHelper\SimHelper.csproj') -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:PublishTrimmed=true -o $simHelperOut
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish a échoué : SimHelper' }

Get-ChildItem $out -Recurse -Filter *.exe | ForEach-Object {
    '{0,-60} {1,8:N1} Mo' -f $_.FullName.Substring($PSScriptRoot.Length + 1), ($_.Length / 1MB)
}
