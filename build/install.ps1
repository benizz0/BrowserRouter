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
    Les menus contextuels déjà présents (--add-context-menu, --add-modern-context-menu) sont recréés
    avec l'exe machine ; -AllUsers -Uninstall les retire du compte de l'utilisateur.
  Dans les deux cas, il reste à choisir BrowserRouter pour HTTP et HTTPS dans Paramètres
  (choix protégé par Windows, par utilisateur). La configuration (%APPDATA%\BrowserRouter)
  n'est jamais touchée.
  -ModernContextMenu (avec -AllUsers, Windows 11) : menu contextuel moderne sur les .exe et .lnk.
    Copie BrowserRouter.Shell.dll, BrowserRouter.Shell.msix et browserrouter.png à côté de l'exe,
    enregistre le package d'identité non signé (Add-AppxPackage -AllowUnsigned -ExternalLocation,
    partie administrateur), puis lance "browserrouter --add-modern-context-menu" (liste HKCU).
    -AllUsers -Uninstall retire toujours ce package s'il est présent.
.EXAMPLE
  build\install.ps1 -AllUsers
.EXAMPLE
  build\install.ps1 -AllUsers -ModernContextMenu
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
    [switch]$ModernContextMenu,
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
# Menu contextuel moderne : fichiers à côté de l'exe et nom du package (AppxManifest.xml de BrowserRouter.Shell).
$shellFiles = @('BrowserRouter.Shell.dll', 'BrowserRouter.Shell.msix', 'browserrouter.png')
$shellPackage = 'BrowserRouter.ContextMenu'
# Menus contextuels de l'utilisateur (ContextMenu.VerbKey("exefile") et ModernContextMenu.Key).
$classicMenuKey = 'HKCU:\Software\Classes\exefile\shell\BrowserRouter'
$modernMenuKey = 'HKCU:\Software\BrowserRouter\ContextMenu'

if ($ModernContextMenu -and -not $AllUsers) {
    throw '-ModernContextMenu demande -AllUsers : un package non signé ne s''enregistre qu''en administrateur.'
}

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

# Appx (Add-AppxPackage…) n'est fiable que sous Windows PowerShell 5.1 : commande lancée dans powershell.exe.
function Invoke-Appx([string]$Command) {
    & "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "`$ErrorActionPreference = 'Stop'; $Command"
    if ($LASTEXITCODE -ne 0) { throw "Commande Appx en échec (code $LASTEXITCODE) : $Command" }
}

# Package d'identité du menu moderne (partie administrateur). Même version déjà enregistrée pour ce compte = refus :
# on la retire d'abord, pour ce compte seulement (les autres utilisateurs qui l'ont enregistrée gardent leur menu).
function Register-ShellPackage([string]$Directory) {
    Unregister-ShellPackage -CurrentUser
    $msix = Join-Path $Directory 'BrowserRouter.Shell.msix'
    Invoke-Appx "Add-AppxPackage -Path '$msix' -ExternalLocation '$Directory' -AllowUnsigned"
    Write-Host "Package du menu contextuel moderne enregistré : $shellPackage"
}

# Désinstallation : tous les comptes (les fichiers du dossier d'installation disparaissent pour tout le monde).
# -CurrentUser : compte qui exécute la partie administrateur seulement (rafraîchissement).
function Unregister-ShellPackage([switch]$CurrentUser) {
    $scope = if ($CurrentUser) { '' } else { ' -AllUsers' }
    Invoke-Appx "Get-AppxPackage$scope -Name '$shellPackage' | ForEach-Object { Remove-AppxPackage -Package `$_.PackageFullName$scope; Write-Output ('Package retiré : ' + `$_.PackageFullName) }"
}

# La DLL du menu reste chargée dans explorer.exe (Native AOT : jamais déchargée) : un fichier verrouillé est
# renommé (permis pour une DLL chargée) puis supprimé au prochain redémarrage.
function Remove-LockedFile([string]$Path) {
    try {
        Remove-Item $Path -Force
        return $true
    }
    catch {
        $old = "$Path.$([guid]::NewGuid().ToString('N')).old"
        Move-Item $Path $old -Force
        if (-not ('BrowserRouterInstall.Files' -as [type])) {
            Add-Type -Namespace BrowserRouterInstall -Name Files -MemberDefinition @'
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern bool MoveFileEx(string existing, string newName, int flags);
'@
        }
        [void][BrowserRouterInstall.Files]::MoveFileEx($old, $null, 4) # MOVEFILE_DELAY_UNTIL_REBOOT
        Write-Host "En cours d'utilisation par l'Explorateur, supprimé au prochain redémarrage : $Path"
        return $false
    }
}

function Install-ShellFiles([string]$From, [string]$Directory) {
    foreach ($name in $shellFiles) {
        $target = Join-Path $Directory $name
        if (Test-Path $target) { [void](Remove-LockedFile $target) }
        Copy-Item (Join-Path $From $name) $target -Force
        Write-Host "Installé : $target"
    }
}

function Remove-Files([string]$Directory, [string]$Scope) {
    $exe = Join-Path $Directory $exeName
    if (Test-Path $exe) { Remove-Item $exe -Force; Write-Host "Supprimé : $exe" }
    foreach ($name in $shellFiles) {
        $file = Join-Path $Directory $name
        if ((Test-Path $file) -and (Remove-LockedFile $file)) { Write-Host "Supprimé : $file" }
    }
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
            Unregister-ShellPackage
            Remove-Files $InstallDir 'Machine'
        }
        else {
            Install-Files $Source $InstallDir 'Machine'
            if ($ModernContextMenu) {
                Install-ShellFiles (Split-Path $Source -Parent) $InstallDir
                Register-ShellPackage $InstallDir
            }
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
        $missingShell = $ModernContextMenu -and @($shellFiles | Where-Object { -not (Test-Path (Join-Path $root "publish\aot\$_")) }).Count -gt 0
        if (-not (Test-Path $Source) -or $missingShell) { & (Join-Path $PSScriptRoot 'publish.ps1') -Variant aot -ModernContextMenu:$ModernContextMenu }
    }
    if (-not (Test-Path $Source)) { throw "Exe introuvable : $Source" }
    $Source = (Resolve-Path $Source).Path
    if ($ModernContextMenu) {
        foreach ($name in $shellFiles) {
            $file = Join-Path (Split-Path $Source -Parent) $name
            if (-not (Test-Path $file)) { throw "Menu moderne : $file introuvable (build\publish.ps1 -ModernContextMenu)." }
        }
    }
}

if ($AllUsers) {
    # 0. Désinstallation : menus contextuels de l'utilisateur (HKCU) retirés tant que l'exe existe. La partie
    #    administrateur peut tourner sous un autre compte : son --unregister ne voit pas ce HKCU, et le menu
    #    classique resterait là, vers un exe supprimé. Commande lancée seulement si sa clé existe : un exe plus
    #    ancien que la commande la prendrait pour une URL.
    if ($Uninstall -and (Test-Path $installedExe)) {
        if (Test-Path $classicMenuKey) { [void](Invoke-Router $installedExe @('--remove-context-menu') -Quiet) }
        if (Test-Path $modernMenuKey) { [void](Invoke-Router $installedExe @('--remove-modern-context-menu') -Quiet) }
    }

    # 1. Partie machine, avec élévation (une invite UAC) sauf si déjà administrateur.
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-AllUsers', '-Elevated', '-InstallDir', $InstallDir)
    if ($Uninstall) { $arguments += '-Uninstall' } else { $arguments += @('-Source', $Source) }
    if ($NoRegister) { $arguments += '-NoRegister' }
    if ($ModernContextMenu) { $arguments += '-ModernContextMenu' }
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
        # Menus de l'utilisateur, recréés à l'étape 3 : --unregister ci-dessous les efface, et le menu classique
        # contient le chemin de l'exe (celui de l'installation par utilisateur, supprimé ci-dessous).
        $hadContextMenu = Test-Path $classicMenuKey
        $hadModernMenu = Test-Path $modernMenuKey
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
        # 3. Menus dans le HKCU de l'utilisateur, avec l'exe machine (après --unregister ci-dessus, qui les efface).
        if ($hadContextMenu) { [void](Invoke-Router $machineExe @('--add-context-menu')) }
        if ($ModernContextMenu -or $hadModernMenu) { [void](Invoke-Router $machineExe @('--add-modern-context-menu')) }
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
