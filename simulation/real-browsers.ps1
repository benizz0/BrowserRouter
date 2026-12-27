<#
.SYNOPSIS
  Vrais navigateurs : le lien arrive-t-il, dans le bon profil ? (Chrome, Edge, Firefox ; Windows, Linux, macOS)
.DESCRIPTION
  CI SEULEMENT (machine jetable) : écrit config.json et des profils dans le vrai compte, et arrête les navigateurs.
  Les autres tests de bout en bout utilisent de faux navigateurs : ils vérifient les arguments, pas que le navigateur
  les accepte (Firefox, par exemple, quitte sans rien ouvrir si -osint est mal placé).

  Un serveur HTTP local note les pages demandées. Pour chaque navigateur installé, le routeur ouvre :
    1. une page dans un profil, navigateur fermé ;
    2. une page en navigation privée dans ce profil, navigateur ouvert ;
    3. une page dans ce profil, navigateur ouvert ;
    4. une page sans profil, navigateur fermé.
  Vérifie que chaque page est chargée, que 1 et 3 sont dans l'historique de ce profil et que 2 n'y est pas.
  Linux : à lancer sous xvfb-run.
.EXAMPLE
  $env:CI = 'true'; simulation/real-browsers.ps1 -Router publish/aot/browserrouter.exe
#>
#Requires -Version 7
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Router,
    [string]$Results = (Join-Path $PSScriptRoot 'results/real-browsers')
)
$ErrorActionPreference = 'Stop'
if ($env:CI -ne 'true') { throw 'CI seulement : change le vrai compte (config.json, profils des navigateurs).' }
$Router = (Resolve-Path $Router).Path
New-Item -ItemType Directory -Force $Results | Out-Null
$report = Join-Path $Results 'report.txt'
Set-Content $report ''

$configHome = [Environment]::GetFolderPath('ApplicationData', 'DoNotVerify')   # même dossier que le routeur
$dataHome = $IsWindows ? $env:LOCALAPPDATA : $configHome
$browsers = @(
    @{ Name = 'chrome'; Processes = 'chrome', 'Google Chrome'; Profile = 'Profile 2'
       Data = Join-Path $dataHome ($IsWindows ? 'Google/Chrome/User Data' : $IsMacOS ? 'Google/Chrome' : 'google-chrome') }
    @{ Name = 'edge'; Processes = 'msedge', 'Microsoft Edge'; Profile = 'Profile 2'
       Data = Join-Path $dataHome ($IsWindows ? 'Microsoft/Edge/User Data' : $IsMacOS ? 'Microsoft Edge' : 'microsoft-edge') }
    @{ Name = 'firefox'; Processes = , 'firefox'; Profile = 'br-work'; Data = Join-Path $Results 'firefox-br-work' }
)

# --- Configuration ---
$rules = foreach ($b in $browsers) {
    [ordered]@{ urlContains = "/$($b.Name)-private"; browser = $b.Name; profile = $b.Profile; incognito = $true }
    [ordered]@{ urlContains = "/$($b.Name)-profile"; browser = $b.Name; profile = $b.Profile }
    [ordered]@{ urlContains = "/$($b.Name)-plain"; browser = $b.Name }
}
$configDirectory = Join-Path $configHome 'BrowserRouter'
New-Item -ItemType Directory -Force $configDirectory | Out-Null
[ordered]@{ default = @{ browser = 'chrome' }; rules = @($rules) } | ConvertTo-Json -Depth 5 |
    Set-Content (Join-Path $configDirectory 'config.json')

# --- Serveur local ---
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
$server = [Net.HttpListener]::new()
$server.Prefixes.Add("http://127.0.0.1:$port/")
$server.Start()
$script:pending = $server.GetContextAsync()
$seen = [Collections.Generic.HashSet[string]]::new()

function Wait-Page([string]$Path, [int]$Seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    while (-not $seen.Contains($Path) -and [DateTime]::UtcNow -lt $deadline) {
        if (-not $script:pending.Wait(200)) { continue }
        $context = $script:pending.Result
        $script:pending = $server.GetContextAsync()
        [void]$seen.Add($context.Request.Url.AbsolutePath)
        $body = [Text.Encoding]::UTF8.GetBytes("<!doctype html><title>$($context.Request.Url.AbsolutePath)</title>ok")
        $context.Response.ContentType = 'text/html'
        try { $context.Response.Close($body, $false) } catch { }   # connexion fermée par le navigateur
    }
    $seen.Contains($Path)
}

# --- Navigateurs ---
function Stop-Browser($Browser) {
    Get-Process -Name $Browser.Processes -ErrorAction Ignore | Stop-Process -Force -ErrorAction Ignore
    Start-Sleep 2
}

function Start-Router([string[]]$Arguments, [switch]$Capture) {
    $info = [Diagnostics.ProcessStartInfo]::new($Router)
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $Capture
    foreach ($a in $Arguments) { $info.ArgumentList.Add($a) }
    $process = [Diagnostics.Process]::Start($info)
    $output = $Capture ? $process.StandardOutput.ReadToEnd() : ''
    if (-not $process.WaitForExit(15000)) { throw "browserrouter toujours en cours : $Arguments" }
    @{ ExitCode = $process.ExitCode; Output = $output }
}

# Texte de l'URL dans la base SQLite de l'historique (ou son journal), lue pendant que le navigateur l'écrit.
function Test-History([string]$Directory, [string]$Url) {
    foreach ($file in Get-ChildItem $Directory -File -ErrorAction Ignore | Where-Object Name -Match '^(History|places\.sqlite)(-wal|-journal)?$') {
        if (-not $IsWindows) {   # sans verrou : celui de .NET (flock) échoue sur macOS si le navigateur garde le sien
            grep -qaF -- $Url $file.FullName 2>$null
            if ($LASTEXITCODE -eq 0) { return $true }
            continue
        }
        try {
            $stream = [IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite, Delete')
            try { $text = [IO.StreamReader]::new($stream, [Text.Encoding]::Latin1).ReadToEnd() } finally { $stream.Dispose() }
            if ($text.Contains($Url)) { return $true }
        } catch [IO.IOException] { }
    }
    $false
}
function Wait-History([string]$Directory, [string]$Url, [int]$Seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    while (-not (Test-History $Directory $Url)) {
        if ([DateTime]::UtcNow -gt $deadline) { return $false }
        Start-Sleep -Milliseconds 500
    }
    $true
}

$script:failed = 0
function Write-Result([string]$Name, [bool]$Ok, [string]$Detail = '') {
    if (-not $Ok) { $script:failed++ }
    "$($Ok ? 'PASS' : 'FAIL')  $Name  $Detail" | Tee-Object -Append $report | Out-Host
}
function Open-Page($Browser, [string]$Page, [int]$Seconds) {
    $path = "/$($Browser.Name)-$Page"
    $run = Start-Router "http://127.0.0.1:$port$path"
    $loaded = Wait-Page $path $Seconds
    Write-Result "$($Browser.Name)-$Page" ($loaded -and $run.ExitCode -eq 0) "loaded=$loaded exit=$($run.ExitCode)"
}

foreach ($b in $browsers) {
    $test = (Start-Router '--test', "http://127.0.0.1:$port/$($b.Name)-profile" -Capture).Output
    if ($test -match 'introuvable') { "SKIP  $($b.Name)  absent" | Tee-Object -Append $report | Out-Host; continue }
    ($test -split "`n" | Select-String '^Commande').Line | Tee-Object -Append $report | Out-Host

    Stop-Browser $b
    New-Item -ItemType Directory -Force $b.Data | Out-Null
    if ($b.Name -eq 'firefox') {
        $firefox = [regex]::Match($test, '(?m)^Commande : (?:"([^"]+)"|(\S+))')
        $exe = $firefox.Groups[1].Value + $firefox.Groups[2].Value
        & $exe --headless -CreateProfile "$($b.Profile) $($b.Data)" 2>&1 | Out-Null
        Start-Sleep 3
        $history = $b.Data
    } else {
        New-Item -ItemType File -Force (Join-Path $b.Data 'First Run') | Out-Null   # pas de fenêtre de bienvenue
        $history = Join-Path $b.Data $b.Profile
    }

    Open-Page $b 'profile-cold' 60
    Open-Page $b 'private' 30
    Open-Page $b 'profile-open' 30
    $url = "http://127.0.0.1:$port/$($b.Name)"
    $kept = (Wait-History $history "$url-profile-open" 45) -and (Wait-History $history "$url-profile-cold" 5)
    $detail = "profil « $($b.Profile) »"
    if (-not $kept) {   # où l'historique a-t-il été écrit ?
        $detail += ' ; ' + (Get-ChildItem $b.Data -Recurse -File -Depth 1 -ErrorAction Ignore | Where-Object Name -Match '^History' |
            ForEach-Object { "$($_.Directory.Name)/$($_.Name) $($_.Length) o, URL=$(Test-History $_.DirectoryName $url)" } | Join-String -Separator ' ; ')
    }
    Write-Result "$($b.Name)-history" $kept $detail
    Write-Result "$($b.Name)-private-not-in-history" ($kept -and -not (Test-History $history "$url-private"))
    Stop-Browser $b
    Open-Page $b 'plain' 60
    Stop-Browser $b
}

$unexpected = Get-ChildItem $configDirectory -Recurse -File | Where-Object Name -NE 'config.json'
Write-Result 'privacy' (-not $unexpected) "$unexpected"
$server.Stop()
"Résultat : $script:failed échec(s)" | Tee-Object -Append $report | Out-Host
exit ($script:failed -gt 0 ? 1 : 0)
