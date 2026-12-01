<#
.SYNOPSIS
  Installe browserrouter (commande dans le PATH + enregistrement comme navigateur).
.DESCRIPTION
  Par utilisateur (défaut, sans admin) :
    %LOCALAPPDATA%\Programs\BrowserRouter, PATH utilisateur, "browserrouter --register" (HKCU).
    Limite : Windows 11 24H2+ n'affiche pas les navigateurs enregistrés seulement dans HKCU dans
    Paramètres > Applications par défaut.
  -AllUsers (recommandé sur Windows 11, une invite UAC) :
    C:\Program Files\BrowserRouter, PATH machine, "browserrouter --register --machine" (HKLM),
    puis retrait de l'installation par utilisateur éventuelle (évite un doublon dans Paramètres).
  Dans les deux cas, il reste à choisir BrowserRouter pour HTTP et HTTPS dans Paramètres
  (choix protégé par Windows, par utilisateur). La configuration (%APPDATA%\BrowserRouter)
  n'est jamais touchée.
.EXAMPLE
  build\install.ps1 -AllUsers
.EXAMPLE
  build\install.ps1 -AllUsers -Uninstall
#>
[CmdletBinding()]
param(
    [switch]$AllUsers,
    [switch]$Uninstall,
    [string]$Source,
    [string]$InstallDir,
    [switch]$NoRegister,
    # Interne : instance relancée avec élévation par -AllUsers.
    [switch]$Elevated
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exeName = 'browserrouter.exe'
$userDir = Join-Path $env:LOCALAPPDATA 'Programs\BrowserRouter'
$machineDir = Join-Path $env:ProgramFiles 'BrowserRouter'
if (-not $InstallDir) { $InstallDir = if ($AllUsers) { $machineDir } else { $userDir } }
$installedExe = Join-Path $InstallDir $exeName
$elevatedLog = Join-Path $env:TEMP 'browserrouter-install-elevated.log'

function Test-SameDirectory([string]$A, [string]$B) {
    return [string]::Equals($A.Trim().TrimEnd('\'), $B.Trim().TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)
}

function Test-Admin {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# PATH lu/écrit brut dans le registre : garde les %VARIABLES% non développées et le type
# REG_EXPAND_SZ (Environment.SetEnvironmentVariable les perdrait). N'ajoute/retire que $Directory.
function Update-PathEntry([string]$Directory, [ValidateSet('User', 'Machine')][string]$Scope, [switch]$Remove) {
    $key = if ($Scope -eq 'User') {
        [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    } else {
        [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager\Environment', $true)
    }
    try {
        $current = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $kind = if ($key.GetValueNames() -contains 'Path') { $key.GetValueKind('Path') } else { [Microsoft.Win32.RegistryValueKind]::ExpandString }
        $entries = @($current -split ';' | Where-Object { $_.Trim() })
        $present = @($entries | Where-Object { Test-SameDirectory $_ $Directory }).Count -gt 0
        if ($Remove) {
            if (-not $present) { return $false }
            $entries = @($entries | Where-Object { -not (Test-SameDirectory $_ $Directory) })
        }
        else {
            if ($present) { return $false }
            $entries += $Directory
        }
        $key.SetValue('Path', ($entries -join ';'), $kind)
    }
    finally {
        $key.Dispose()
    }
    Send-EnvironmentChanged
    return $true
}

# Prévient Explorer : les terminaux ouverts ensuite voient le nouveau PATH.
function Send-EnvironmentChanged {
    if (-not ('BrowserRouterInstall.Native' -as [type])) {
        Add-Type -Namespace BrowserRouterInstall -Name Native -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
'@
    }
    $result = [UIntPtr]::Zero
    [void][BrowserRouterInstall.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
}

# browserrouter écrit en UTF-8 quand sa sortie est redirigée : la lire en UTF-8 (sinon accents cassés),
# en rétablissant ensuite l'encodage de la console.
function Invoke-Router([string]$Exe, [string[]]$Arguments, [switch]$Quiet) {
    $previous = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        # Pipeline obligatoire : pour un exe GUI (WinExe), "$x = & exe" ne capture rien et n'attend pas
        # la fin (constaté avec PowerShell 7.6) ; "& exe | ..." redirige la sortie et attend.
        $output = & $Exe @Arguments | ForEach-Object { $_ }
        $code = $LASTEXITCODE
        if (-not $Quiet) { $output | Out-Host }
        return $code
    }
    finally {
        [Console]::OutputEncoding = $previous
    }
}

# Lecture seule du choix de l'utilisateur (UserChoiceLatest sur Windows 11 récent, sinon UserChoice).
function Test-DefaultBrowser {
    foreach ($protocol in 'http', 'https') {
        $base = "HKCU:\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\$protocol"
        $progId = (Get-ItemProperty "$base\UserChoiceLatest\ProgId" -ErrorAction SilentlyContinue).ProgId
        if (-not $progId) { $progId = (Get-ItemProperty "$base\UserChoice" -ErrorAction SilentlyContinue).ProgId }
        if ($progId -ne 'BrowserRouterURL') { return $false }
    }
    return $true
}

function Set-SessionPath([string]$Directory, [switch]$Remove) {
    $entries = @($env:PATH -split ';' | Where-Object { $_ -and -not (Test-SameDirectory $_ $Directory) })
    if (-not $Remove) { $entries += $Directory }
    $env:PATH = $entries -join ';'
}

function Install-Files([string]$From, [string]$Directory, [string]$Scope) {
    New-Item -ItemType Directory -Force -Path $Directory | Out-Null
    Copy-Item $From (Join-Path $Directory $exeName) -Force
    Write-Host "Installé : $(Join-Path $Directory $exeName)"
    if (Update-PathEntry $Directory $Scope) { Write-Host "Ajouté au PATH ($Scope) : $Directory" }
    else { Write-Host "Déjà dans le PATH ($Scope) : $Directory" }
}

function Remove-Files([string]$Directory, [string]$Scope) {
    $exe = Join-Path $Directory $exeName
    if (Test-Path $exe) { Remove-Item $exe -Force; Write-Host "Supprimé : $exe" }
    if ((Test-Path $Directory) -and -not (Get-ChildItem $Directory -Force)) { Remove-Item $Directory -Force }
    if (Update-PathEntry $Directory $Scope -Remove) { Write-Host "Retiré du PATH ($Scope) : $Directory" }
}

# --- Partie administrateur de -AllUsers (exécutée dans la fenêtre élevée) ---
if ($Elevated) {
    $exitCode = 0
    Start-Transcript -Path $elevatedLog -Force | Out-Null
    try {
        if ($Uninstall) {
            if (Test-Path $installedExe) { [void](Invoke-Router $installedExe @('--unregister', '--machine')) }
            Remove-Files $InstallDir 'Machine'
        }
        else {
            Install-Files $Source $InstallDir 'Machine'
            if (-not $NoRegister) {
                $code = Invoke-Router $installedExe @('--register', '--machine')
                if ($code -ne 0) { throw "--register --machine a renvoyé $code" }
            }
        }
    }
    catch {
        Write-Host "ÉCHEC : $_"
        $exitCode = 1
    }
    finally {
        Stop-Transcript | Out-Null
    }
    exit $exitCode
}

# --- Préparation (utilisateur) ---
if (-not $Uninstall) {
    if (-not $Source) {
        $Source = Join-Path $root "publish\aot\$exeName"
        if (-not (Test-Path $Source)) { & (Join-Path $PSScriptRoot 'publish.ps1') -Variant aot }
    }
    if (-not (Test-Path $Source)) { throw "Exe introuvable : $Source" }
    $Source = (Resolve-Path $Source).Path
}

if ($AllUsers) {
    # 1. Partie machine, avec élévation (une invite UAC) sauf si déjà administrateur.
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-AllUsers', '-Elevated', '-InstallDir', $InstallDir)
    if ($Uninstall) { $arguments += '-Uninstall' } else { $arguments += @('-Source', $Source) }
    if ($NoRegister) { $arguments += '-NoRegister' }
    $shell = (Get-Process -Id $PID).Path
    if (Test-Admin) {
        & $shell @arguments
        $code = $LASTEXITCODE
    }
    else {
        Write-Host 'Élévation demandée (UAC) pour la partie machine...'
        $quoted = $arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
        $process = Start-Process $shell -ArgumentList ($quoted -join ' ') -Verb RunAs -Wait -PassThru
        $code = $process.ExitCode
    }
    if (Test-Path $elevatedLog) {
        # Transcription : en-tête entre les 2 premières lignes d'étoiles, pied après la 3e ; garder le milieu.
        $log = @(Get-Content $elevatedLog -Encoding UTF8)
        $stars = @(for ($i = 0; $i -lt $log.Count; $i++) { if ($log[$i] -match '^\*{10,}') { $i } })
        if ($stars.Count -ge 3) { $log = $log[($stars[1] + 1)..($stars[2] - 1)] }
        $log | Out-Host
    }
    if ($code -ne 0) { throw "La partie administrateur a échoué (code $code)." }

    if ($Uninstall) {
        Set-SessionPath $InstallDir -Remove
    }
    else {
        Set-SessionPath $InstallDir
        # 2. Retire l'éventuelle installation par utilisateur : sinon BrowserRouter apparaît en double.
        $machineExe = Join-Path $InstallDir $exeName
        $userRegistered = (Get-ItemProperty 'HKCU:\Software\RegisteredApplications' -ErrorAction SilentlyContinue).BrowserRouter
        if ($userRegistered -and -not $NoRegister) { [void](Invoke-Router $machineExe @('--unregister') -Quiet) }
        $userPath = [string](Get-ItemProperty 'HKCU:\Environment' -ErrorAction SilentlyContinue).Path
        $inUserPath = @($userPath -split ';' | Where-Object { $_ -and (Test-SameDirectory ([Environment]::ExpandEnvironmentVariables($_)) $userDir) }).Count -gt 0
        if ((Test-Path (Join-Path $userDir $exeName)) -or $inUserPath) {
            Remove-Files $userDir 'User'
            Set-SessionPath $userDir -Remove
            Write-Host 'Installation par utilisateur retirée (remplacée par l''installation machine).'
        }
    }
}
elseif ($Uninstall) {
    if (Test-Path $installedExe) { [void](Invoke-Router $installedExe @('--unregister')) }
    else { Write-Host "Pas d'exe installé dans $InstallDir" }
    Remove-Files $InstallDir 'User'
    Set-SessionPath $InstallDir -Remove
}
else {
    Install-Files $Source $InstallDir 'User'
    Set-SessionPath $InstallDir
    if (-not $NoRegister) { [void](Invoke-Router $installedExe @('--register')) }
}

Write-Host ''
Write-Host "Configuration conservée : $env:APPDATA\BrowserRouter"
if (-not $Uninstall) {
    Write-Host 'Terminé. Dans un nouveau terminal : browserrouter --help'
    if ($NoRegister) { }
    elseif (Test-DefaultBrowser) { Write-Host 'BrowserRouter est le navigateur par défaut pour http et https.' }
    else { Write-Host 'Reste à faire : dans Paramètres > Applications par défaut > BrowserRouter, choisir BrowserRouter pour HTTP et HTTPS.' }
}
