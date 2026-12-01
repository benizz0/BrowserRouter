<#
  Runs INSIDE Windows Sandbox (LogonCommand), Windows PowerShell 5.1.
  Keep this file ASCII-only: PS 5.1 reads BOM-less scripts as ANSI.

  1. Copies router + SimHelper from the read-only mapped folder to C:\SimLocal.
  2. Creates the fake callers (Postman.exe, code.exe, ...) and the fake chrome.exe.
  3. Writes %APPDATA%\BrowserRouter\config.json from scenarios\<scenario>.json,
     plus fake Chrome / Firefox profiles and .lnk shortcuts when the scenario has some.
  4. Basic  : runs the automated cases, opens report.txt.
     Chrome : installs real Chrome, opens a PowerShell window with sample commands.
#>
param(
    [ValidateSet('Basic', 'Chrome')]
    [string]$Scenario = 'Basic'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Sim = 'C:\Sim'
$Local = 'C:\SimLocal'
$Stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$ResultsDir = Join-Path 'C:\Results' "$Stamp-$Scenario"
$ScenarioFile = Join-Path $Sim ("scenarios\{0}.json" -f $Scenario.ToLowerInvariant())

function Install-Chrome {
    $exe = Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'
    if (Test-Path $exe) { return $exe }

    $msi = Get-ChildItem (Join-Path $Sim 'installers') -Filter '*.msi' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($msi) {
        $msiPath = $msi.FullName
        Write-Host "Chrome: local installer $msiPath"
    }
    else {
        $msiPath = Join-Path $env:TEMP 'chrome.msi'
        $url = 'https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi'
        Write-Host "Chrome: downloading $url"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $url -OutFile $msiPath -UseBasicParsing
    }

    $p = Start-Process msiexec.exe -ArgumentList "/i `"$msiPath`" /qn /norestart" -Wait -PassThru
    if (-not (Test-Path $exe)) { throw "Chrome install failed (msiexec exit code $($p.ExitCode))" }
    return $exe
}

function Write-RouterConfig([object]$ConfigTemplate, [string]$ChromePath) {
    # Every property of the scenario "config" block is copied as is; chromePath is injected.
    $config = [ordered]@{ chromePath = $ChromePath }
    foreach ($property in $ConfigTemplate.PSObject.Properties) {
        if ($property.Name -ne 'chromePath') { $config[$property.Name] = $property.Value }
    }
    $dir = Join-Path $env:APPDATA 'BrowserRouter'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $path = Join-Path $dir 'config.json'
    $config | ConvertTo-Json -Depth 6 | Set-Content -Path $path -Encoding UTF8
    Copy-Item $path (Join-Path $ResultsDir 'config.json')
    Write-Host "Config written: $path"
}

# Fake browser profiles, read by --list-profiles and --add-context-menu (scenario "chromeProfiles" / "firefoxProfiles").
function Write-FakeProfiles([object]$Data) {
    if ($Data.chromeProfiles) {
        $cache = [ordered]@{}
        foreach ($p in $Data.chromeProfiles) { $cache[$p.directory] = @{ name = $p.name } }
        $dir = Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        @{ profile = @{ info_cache = $cache } } | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $dir 'Local State') -Encoding UTF8
    }
    if ($Data.firefoxProfiles) {
        $ini = New-Object System.Collections.Generic.List[string]
        $i = 0
        foreach ($p in $Data.firefoxProfiles) {
            $ini.Add("[Profile$i]"); $ini.Add("Name=$($p.name)"); $ini.Add('IsRelative=1'); $ini.Add("Path=Profiles/p$i")
            if ($p.default) { $ini.Add('Default=1') }
            $ini.Add('')
            $i++
        }
        $dir = Join-Path $env:APPDATA 'Mozilla\Firefox'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Set-Content -Path (Join-Path $dir 'profiles.ini') -Value $ini -Encoding UTF8
    }
}

# notepad.exe is not available in Windows 11 Sandbox (Store app): show text files in a PowerShell window.
function Show-File([string]$Path) {
    Start-Process powershell.exe -ArgumentList '-NoExit', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', "Get-Content '$Path'"
}

New-Item -ItemType Directory -Force -Path $ResultsDir | Out-Null
Start-Transcript -Path (Join-Path $ResultsDir 'setup.log') | Out-Null
try {
    $data = Get-Content $ScenarioFile -Raw -Encoding UTF8 | ConvertFrom-Json

    # 1-2. Local copies (mapped folders are read-only; renamed exes must live somewhere writable)
    $routerDir = Join-Path $Local 'router'
    $callersDir = Join-Path $Local 'callers'
    $fakeChromeDir = Join-Path $Local 'fakechrome'
    New-Item -ItemType Directory -Force -Path $routerDir, $callersDir, $fakeChromeDir | Out-Null
    Copy-Item (Join-Path $Sim 'out\router\*') $routerDir -Recurse -Force
    $helper = Join-Path $Sim 'out\simhelper\SimHelper.exe'
    foreach ($caller in $data.callers) {
        Copy-Item $helper (Join-Path $callersDir $caller) -Force
    }
    foreach ($fakeBrowser in 'chrome.exe', 'msedge.exe', 'firefox.exe') {
        Copy-Item $helper (Join-Path $fakeChromeDir $fakeBrowser) -Force
    }
    # Shortcuts to callers (scenario "shortcuts"), for the context menu of .lnk files
    if ($data.shortcuts) {
        $wsh = New-Object -ComObject WScript.Shell
        foreach ($shortcut in $data.shortcuts) {
            $lnk = $wsh.CreateShortcut((Join-Path $callersDir $shortcut.name))
            $lnk.TargetPath = Join-Path $callersDir $shortcut.target
            $lnk.Save()
        }
    }
    Write-FakeProfiles $data

    # 3. Router config
    if ($Scenario -eq 'Chrome') {
        $chromePath = Install-Chrome
    }
    else {
        $chromePath = Join-Path $fakeChromeDir 'chrome.exe'
    }
    Write-RouterConfig $data.config $chromePath

    # 4. Run
    if ($Scenario -eq 'Basic') {
        & (Join-Path $Sim 'scripts\run-scenarios.ps1') -ScenarioFile $ScenarioFile -ResultsDir $ResultsDir -LocalRoot $Local
        Show-File (Join-Path $ResultsDir 'report.txt')
    }
    else {
        $router = Join-Path $routerDir 'browserrouter.exe'
        # Registers BrowserRouter and opens Settings: pick BrowserRouter for HTTP/HTTPS by hand.
        # --machine (HKLM): Windows 11 24H2+ Settings only lists machine-registered browsers. Sandbox user is admin.
        & $router --register --machine | Out-File -FilePath (Join-Path $ResultsDir 'register.txt') -Encoding UTF8
        $help = @"
BrowserRouter sandbox - real Chrome
  Router : $router
  Config : $env:APPDATA\BrowserRouter\config.json
  (no log: use --test to see why a link goes to a profile)

1. In the Settings window: Default apps > BrowserRouter > set HTTP and HTTPS to BrowserRouter.
2. Through the default browser (ShellExecute, like a real app):
  & '$callersDir\Postman.exe' call --shell 'https://example.com/?via=shell'
  & '$router' --test 'https://login.microsoftonline.com/' | Out-Host
  & '$router' --list-profiles | Out-Host

Direct calls (no association needed):
  & '$callersDir\Postman.exe' call --exec '$router' 'https://example.com/?from=postman'
  & '$callersDir\code.exe'    call --exec '$router' 'https://example.com/?from=code'
  & '$callersDir\Unknown.exe' call --exec '$router' 'https://example.com/?from=unknown'
  & '$callersDir\Postman.exe' call --cmd  '$router' 'https://example.com/?via=cmd'
  & '$callersDir\Unknown.exe' call --exec '$router' 'https://login.microsoftonline.com/'
"@
        $helpFile = Join-Path $Local 'HELP.txt'
        Set-Content -Path $helpFile -Value $help -Encoding UTF8
        Show-File $helpFile
    }
}
catch {
    Write-Host "SETUP FAILED: $_"
    Set-Content -Path (Join-Path $ResultsDir 'report.txt') -Value "SETUP FAILED: $_`r`n$($_.ScriptStackTrace)"
    Show-File (Join-Path $ResultsDir 'report.txt')
}
finally {
    Stop-Transcript | Out-Null
}
