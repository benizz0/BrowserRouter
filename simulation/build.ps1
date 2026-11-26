<#
  Publie router.exe et SimHelper.exe en self-contained single-file dans simulation\out\
  (la Windows Sandbox n'a pas de runtime .NET 8).
#>
[CmdletBinding()]
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'

function Invoke-Publish([string]$Project, [string]$Destination, [string[]]$Extra) {
    if (Test-Path $Destination) { Remove-Item $Destination -Recurse -Force }
    dotnet publish $Project -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -o $Destination @Extra
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $Project" }
}

Invoke-Publish (Join-Path $root 'src\BrowserRouter\BrowserRouter.csproj') (Join-Path $out 'router') @()
# Trimmed : copié plusieurs fois dans la sandbox (Postman.exe, code.exe, chrome.exe...).
Invoke-Publish (Join-Path $PSScriptRoot 'tools\SimHelper\SimHelper.csproj') (Join-Path $out 'simhelper') @('-p:PublishTrimmed=true')

Get-ChildItem $out -Recurse -Filter *.exe | ForEach-Object {
    '{0,-60} {1,8:N1} Mo' -f $_.FullName.Substring($PSScriptRoot.Length + 1), ($_.Length / 1MB)
}
